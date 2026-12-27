using System;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

using InformationBox.Config;
using InformationBox.Services;
using InformationBox.UI.ViewModels;

using Microsoft.Win32;

using Application = System.Windows.Application;

namespace InformationBox;

/// <summary>
/// Loads configuration, applies the theme, creates the window and tray icon, and keeps the shown status current.
/// </summary>
/// <remarks>
/// Command line: <c>--minimized</c> starts in the tray, <c>--config path</c> tries another configuration file first,
/// <c>--check-config [path]</c> reports mistakes in a configuration and exits.
/// </remarks>
public partial class App : Application {
    // Guard access to shared static state that can be touched from multiple threads (theme changes, tray).
    private static readonly object StateLock = new();
    private static bool _autoThemeEnabled;
    private static MainViewModel? _viewModel;
    private static TrayIconService? _trayIcon;
    private SingleInstance? _instance;
    private DispatcherTimer? _hourlyRefresh;
    private DispatcherTimer? _networkRefresh;
    private DispatcherTimer? _problemRecheck;

    /// <summary>
    /// Handles application startup by loading configuration, tenant state, and initializing the window.
    /// </summary>
    protected override async void OnStartup(StartupEventArgs e) {
        var themeSubscribed = false;

        try {
            base.OnStartup(e);
            var startup = StartupOptions.Parse(e.Args);
            if (startup.CheckConfig) {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var (report, exitCode) = await ConfigCheck.RunAsync(startup.ConfigPath);
                ConfigCheck.Write(report);
                Shutdown(exitCode);
                return;
            }

            _instance = SingleInstance.Acquire();
            if (_instance is null) {
                // A second start opens the window that is already in the tray. Sign-in starts stay quiet.
                if (!startup.Minimized) {
                    SingleInstance.ShowExisting();
                }

                Shutdown();
                return;
            }


            // Subscribe to Windows theme changes
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            themeSubscribed = true;

            var loaded = await ConfigLoader.ForThisComputer(startup.ConfigPath).LoadAsync();
            Logger.Info($"Config loaded from {loaded.Source}");

            TenantContext tenant;
            try {
                tenant = TenantInfoProvider.GetTenantContext();
                Logger.Info($"Tenant context: Id={tenant.TenantId ?? "<null>"} Name={tenant.TenantName ?? "<null>"} Join={tenant.JoinType}");
            } catch (Exception ex) {
                Logger.Error("Tenant detection threw unexpectedly", ex);
                tenant = TenantContext.Unknown;
            }

            var merged = ConfigMerger.Merge(loaded.Config, tenant.TenantId);

            // Load user settings (theme preference, etc.)
            var userSettings = UserSettings.Load();

            // Apply theme: prefer user setting, then config, then auto-detect from Windows
            var userTheme = merged.FeatureFlags.ShowThemePicker ? userSettings.Theme : string.Empty;
            var themeToApply = ResolveTheme(userTheme, merged.Branding.Theme);
            ThemeManager.AccentColor = merged.Branding.PrimaryColor;
            ThemeManager.ApplyTheme(themeToApply);
            Logger.Info($"Theme applied: {ThemeManager.CurrentTheme} (requested={themeToApply}, user={userTheme}, config={merged.Branding.Theme}, autoMode={ThemeManager.IsAutoMode})");

            // Enable auto-switch if user selected "Auto" or (no user preference and config is Auto)
            lock (StateLock) {
                _autoThemeEnabled = string.Equals(userTheme, "Auto", StringComparison.OrdinalIgnoreCase) ||
                                   (string.IsNullOrWhiteSpace(userTheme) &&
                                    string.Equals(merged.Branding.Theme, "Auto", StringComparison.OrdinalIgnoreCase));
            }

            var viewModel = new MainViewModel(merged, loaded.Source, userSettings) { HasConfigPolicy = loaded.HasPolicy, ConfigProblemCount = loaded.Problems.Count };
            viewModel.UpdateTenant(tenant);
            lock (StateLock) {
                _viewModel = viewModel;
            }

            // Load cached data first (provides instant display while live data loads)
            var cacheLoaded = await viewModel.LoadFromCacheAsync();
            if (cacheLoaded) {
                Logger.Info("Cached data loaded for instant display");
            }

            var window = new MainWindow {
                DataContext = viewModel,
                Title = merged.Branding.ProductName,
                Width = merged.Layout.DefaultWidth,
                Height = merged.Layout.DefaultHeight
            };

            // Apply window icon from config
            ApplyWindowIcon(window, merged.Branding.Icon);

            ApplyLayout(window, merged.Layout);

            // Initialize system tray icon and minimize-to-tray behavior
            var enableTray = merged.Layout.TrayOnly;
            // Default behavior: keep the app resident by minimizing to tray when closed (configurable).
            window.MinimizeToTrayOnClose = merged.Layout.MinimizeOnClose || enableTray;

            var trayIcon = new TrayIconService(window, merged.Branding.Icon, merged.Branding.ProductName) {
                MinimizeToTray = enableTray || merged.Layout.MinimizeOnClose
            };
            lock (StateLock) {
                _trayIcon = trayIcon;
            }

            var startHidden = startup.Minimized || merged.Layout.StartMinimized;
            var windowHandle = GetWindowHandle(window);
            if (startHidden && window.MinimizeToTrayOnClose) {
                Logger.Info("Started in the tray");
            } else {
                window.WindowState = startHidden ? WindowState.Minimized : WindowState.Normal;
                window.Show();
            }

            _instance.Listen(() => Dispatcher.InvokeAsync(trayIcon.ShowWindow));
            SingleInstance.RegisterForUpgradeRestart();

            viewModel.StatusLookup = interactive => LookUpStatusAsync(tenant, merged, interactive ? windowHandle : IntPtr.Zero);
            viewModel.PasswordStatusRefreshed += (_, _) => RemindAboutPassword(viewModel, trayIcon, userSettings);

            if (merged.FeatureFlags.NotifyProblems) {
                AnnounceProblems(viewModel, window, trayIcon, userSettings);
            }

            // Only a window the user can see may be followed by a sign-in prompt.
            _ = viewModel.RefreshAsync(interactive: !startHidden);
            StartBackgroundRefresh(viewModel);
        } catch (Exception ex) {
            Logger.Error("Startup failed", ex);

            if (themeSubscribed) {
                SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            }

            TrayIcon?.Dispose();
            ViewModel?.Dispose();

            System.Windows.MessageBox.Show($"Information Box could not start. Details are in {Logger.LogFile}", "Startup error", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static IntPtr GetWindowHandle(Window window) {
        var helper = new WindowInteropHelper(window);
        return helper.Handle != IntPtr.Zero ? helper.Handle : helper.EnsureHandle();
    }

    private static async Task<StatusLookupResult> LookUpStatusAsync(TenantContext tenant, AppConfig config, IntPtr windowHandle) {
        var provider = await ChoosePasswordProviderAsync(tenant, config.Auth, windowHandle).ConfigureAwait(false);
        var status = await provider.GetAsync(config.PasswordPolicy, tenant).ConfigureAwait(false);
        return new StatusLookupResult(status, (provider as GraphPasswordAgeProvider)?.LastIdentity);
    }

    /// <summary>
    /// Refreshes every hour and shortly after the network changes, so a window left open for days stays correct.
    /// </summary>
    private void StartBackgroundRefresh(MainViewModel viewModel) {
        _hourlyRefresh = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
        _hourlyRefresh.Tick += (_, _) => _ = viewModel.RefreshAsync(interactive: false);
        _hourlyRefresh.Start();

        // Connecting to a network raises several events; wait until it settles.
        _networkRefresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _networkRefresh.Tick += (_, _) => {
            _networkRefresh.Stop();
            _ = viewModel.RefreshAsync(interactive: false);
        };
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(() => {
        _networkRefresh?.Stop();
        _networkRefresh?.Start();
    });

    private static void RemindAboutPassword(MainViewModel viewModel, TrayIconService trayIcon, UserSettings settings) {
        var now = DateTimeOffset.UtcNow;
        if (!PasswordReminder.IsDue(viewModel.PasswordStatus, settings.LastPasswordReminder, now)) {
            return;
        }

        trayIcon.ShowNotification(viewModel.ProductName, viewModel.PasswordStatus.AttentionText, System.Windows.Forms.ToolTipIcon.Warning);
        settings.LastPasswordReminder = PasswordReminder.DayKey(now);
        settings.Save();
    }

    private void AnnounceProblems(MainViewModel viewModel, Window window, TrayIconService trayIcon, UserSettings settings) {
        var notifier = new ProblemNotifier(settings);
        _problemRecheck = new DispatcherTimer { Interval = ProblemNotifier.Delay + TimeSpan.FromSeconds(5) };
        _problemRecheck.Tick += (_, _) => {
            _problemRecheck.Stop();
            viewModel.RefreshHealth(force: true);
        };

        void Check() {
            var isSeen = window.IsActive && viewModel.IsHomeSelected;
            var message = notifier.Check(viewModel.Issues.Select(i => i.Issue).ToList(), isSeen, DateTimeOffset.UtcNow);
            if (message is not null) {
                trayIcon.ShowNotification(viewModel.ProductName, message, System.Windows.Forms.ToolTipIcon.Warning);
            }

            if (!notifier.IsWaiting) {
                _problemRecheck.Stop();
            } else if (!_problemRecheck.IsEnabled) {
                _problemRecheck.Start();
            }
        }

        viewModel.IssuesChecked += (_, _) => Check();
        window.Activated += (_, _) => CheckKnown();
        viewModel.PropertyChanged += (_, e) => {
            if (e.PropertyName == nameof(MainViewModel.IsHomeSelected)) CheckKnown();
        };
        CheckKnown(); // The first check can finish while the app is still starting.

        void CheckKnown() {
            if (viewModel.HasIssues) Check();
        }
    }

    /// <summary>
    /// Uses Microsoft Graph on Entra joined devices when an app registration is configured, and Active Directory otherwise.
    /// </summary>
    /// <param name="tenant">Join state of this device.</param>
    /// <param name="auth">Contains the client ID of the app registration.</param>
    /// <param name="parentWindow">Owner for a sign-in window, or zero when no prompt may be shown.</param>
    private static async Task<IPasswordAgeProvider> ChoosePasswordProviderAsync(TenantContext tenant, AuthConfig auth, IntPtr parentWindow) {
        if (tenant.AzureAdJoined && !string.IsNullOrWhiteSpace(auth.ClientId)) {
            var graph = await GraphClientFactory.TryCreateAsync(auth.ClientId, tenant.TenantId, parentWindow).ConfigureAwait(false);
            if (graph is not null) {
                return new GraphPasswordAgeProvider(graph);
            }

            Logger.Info("Graph client unavailable; falling back to Active Directory");
        }

        return new LdapPasswordAgeProvider();
    }

    private static Rect GetWorkArea(MultiMonitorBehavior behavior) {
        var screen = behavior == MultiMonitorBehavior.Primary
            ? System.Windows.Forms.Screen.PrimaryScreen
            : System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        if (screen is null || System.Windows.Forms.Screen.PrimaryScreen is not { } primary) {
            return SystemParameters.WorkArea;
        }

        // Windows Forms reports pixels, WPF positions windows in device-independent units.
        var scale = SystemParameters.PrimaryScreenWidth / primary.Bounds.Width;
        var area = screen.WorkingArea;
        return new Rect(area.X * scale, area.Y * scale, area.Width * scale, area.Height * scale);
    }

    private static void ApplyLayout(Window window, LayoutOptions layout) {
        var workArea = GetWorkArea(layout.MultiMonitor);
        window.Width = Math.Min(window.Width, workArea.Width);
        window.Height = Math.Min(window.Height, workArea.Height);

        // Prefer explicit anchors; fall back to legacy corner values only when anchors are default.
        var horizontal = layout.HorizontalAnchor;
        var vertical = layout.VerticalAnchor;

        var anchorsCustomized = layout.HorizontalAnchor != HorizontalAnchor.Right || layout.VerticalAnchor != VerticalAnchor.Bottom;

        if (!anchorsCustomized) {
            horizontal = layout.PreferredCorner is PreferredCorner.TopRight or PreferredCorner.BottomRight
                ? HorizontalAnchor.Right
                : HorizontalAnchor.Left;
            vertical = layout.PreferredCorner is PreferredCorner.BottomLeft or PreferredCorner.BottomRight
                ? VerticalAnchor.Bottom
                : VerticalAnchor.Top;
        }

        double left = horizontal switch {
            HorizontalAnchor.Center => workArea.Left + (workArea.Width - window.Width) / 2 + layout.OffsetX,
            HorizontalAnchor.Right => workArea.Right - window.Width - layout.OffsetX,
            _ => workArea.Left + layout.OffsetX
        };

        double top = vertical switch {
            VerticalAnchor.Center => workArea.Top + (workArea.Height - window.Height) / 2 + layout.OffsetY,
            VerticalAnchor.Bottom => workArea.Bottom - window.Height - layout.OffsetY,
            _ => workArea.Top + layout.OffsetY
        };

        window.Left = left;
        window.Top = top;
    }

    /// <summary>
    /// Applies a custom window icon from the specified path.
    /// </summary>
    private static void ApplyWindowIcon(Window window, string? iconPath) {
        if (string.IsNullOrWhiteSpace(iconPath))
            return;

        try {
            var fullPath = Path.IsPathRooted(iconPath)
                ? iconPath
                : Path.Combine(AppContext.BaseDirectory, iconPath);

            if (File.Exists(fullPath)) {
                var iconUri = new Uri(fullPath, UriKind.Absolute);
                window.Icon = new BitmapImage(iconUri);
                Logger.Info($"Window icon applied: {fullPath}");
            } else {
                Logger.Info($"Window icon not found: {fullPath}");
            }
        } catch (Exception ex) {
            Logger.Error($"Failed to apply window icon: {ex.Message}");
        }
    }

    /// <summary>
    /// Resolves which theme to apply based on user preference and config.
    /// Returns "Auto" if auto-detection should be used, otherwise a specific theme name.
    /// </summary>
    private static string ResolveTheme(string? userTheme, string configTheme) {
        // 1. User preference takes priority
        if (!string.IsNullOrWhiteSpace(userTheme))
            return userTheme;

        // 2. If config specifies "Auto", return "Auto" (ThemeManager will detect)
        if (string.Equals(configTheme, "Auto", StringComparison.OrdinalIgnoreCase))
            return "Auto";

        // 3. Use config theme
        if (!string.IsNullOrWhiteSpace(configTheme))
            return configTheme;

        // 4. Fall back to auto-detection
        return "Auto";
    }

    /// <summary>
    /// Handles Windows user preference changes (including theme).
    /// </summary>
    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e) {
        // Route entire handling to the UI dispatcher to avoid cross-thread access to WPF resources.
        Current.Dispatcher.InvokeAsync(() => {
            if (SystemParameters.HighContrast || ThemeManager.IsHighContrast) {
                // Also covers a switch between two contrast themes, which changes only the colors.
                if (SystemParameters.HighContrast != ThemeManager.IsHighContrast
                    || e.Category is UserPreferenceCategory.Color or UserPreferenceCategory.General) {
                    ThemeManager.Reapply();
                }

                return;
            }

            // Only react to General category (includes theme changes)
            if (e.Category != UserPreferenceCategory.General)
                return;

            // Only auto-switch if enabled
            bool auto;
            lock (StateLock) {
                auto = _autoThemeEnabled;
            }

            if (!auto)
                return;

            var newTheme = ThemeManager.GetWindowsTheme();
            if (!string.Equals(ThemeManager.CurrentTheme, newTheme, StringComparison.OrdinalIgnoreCase)) {
                Logger.Info($"Windows theme changed, switching to: {newTheme}");
                ThemeManager.ApplyTheme("Auto");
            }
        }, DispatcherPriority.Background); // WPF refreshes its copy of the system colors first.
    }

    /// <summary>
    /// Disables auto theme switching (called when user manually selects a specific theme).
    /// </summary>
    public static void DisableAutoTheme() {
        lock (StateLock) {
            _autoThemeEnabled = false;
        }
    }

    /// <summary>
    /// Enables auto theme switching (called when user selects "Auto").
    /// </summary>
    public static void EnableAutoTheme() {
        lock (StateLock) {
            _autoThemeEnabled = true;
        }
    }

    /// <summary>
    /// Gets the tray icon service for showing notifications.
    /// </summary>
    public static TrayIconService? TrayIcon {
        get {
            lock (StateLock) {
                return _trayIcon;
            }
        }
    }

    private static MainViewModel? ViewModel {
        get {
            lock (StateLock) {
                return _viewModel;
            }
        }
    }

    /// <summary>
    /// Clean up event subscriptions on exit.
    /// </summary>
    protected override void OnExit(ExitEventArgs e) {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        _hourlyRefresh?.Stop();
        _networkRefresh?.Stop();
        _problemRecheck?.Stop();
        SecretClipboard.Clear();
        TrayIcon?.Dispose();
        ViewModel?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
