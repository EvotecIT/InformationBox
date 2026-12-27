using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows;
using AuthIMO.Models;
using InformationBox.Config;
using InformationBox.Services;
using InformationBox.Config.Fixes;
using InformationBox.UI.Commands;
using MessageBox = System.Windows.MessageBox;
using Clipboard = System.Windows.Clipboard;
using Application = System.Windows.Application;

namespace InformationBox.UI.ViewModels;

/// <summary>
/// Primary view model backing the main window.
/// </summary>
public sealed partial class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private string _selectedTheme = "Light";
    private readonly UserSettings _userSettings;
    private readonly SynchronizationContext? _uiContext;
    private bool _isRefreshing;
    private NetworkStatus _networkStatus;
    private DateTime? _lastUpdated;
    private bool _isUsingCachedData;
    private bool _passwordChecked;
    private UserIdentity? _identity;
    private bool _identityFromCache;
    private TenantContext? _currentTenant;

    private bool _disposed;

    /// <summary>
    /// Initializes the view model using the provided configuration and source metadata.
    /// </summary>
    /// <param name="config">Effective configuration for the current tenant.</param>
    /// <param name="source">Identifier describing where the config originated.</param>
    /// <param name="userSettings">User settings for persistence.</param>
    public MainViewModel(AppConfig config, string source, UserSettings userSettings)
        : this(config, source, userSettings, Environment.IsPrivilegedProcess)
    {
    }

    internal MainViewModel(AppConfig config, string source, UserSettings userSettings, bool isProcessElevated)
    {
        _isProcessElevated = isProcessElevated;
        Config = config;
        ConfigSource = source;
        _userSettings = userSettings;
        _uiContext = SynchronizationContext.Current;
        // Use user's saved preference, or "Auto" if in auto mode, or the current applied theme
        _selectedTheme = ShowThemePicker && !string.IsNullOrWhiteSpace(userSettings.Theme)
            ? userSettings.Theme
            : (ThemeManager.IsAutoMode ? "Auto" : ThemeManager.CurrentTheme);
        ProductName = config.Branding.ProductName;
        Links = new ReadOnlyCollection<LinkEntry>(config.Links
            .Where(l => l.Visible && (config.FeatureFlags.ShowHelp || l.Section != LinkSection.Help))
            .OrderBy(l => l.Order)
            .ToArray());
        Contacts = new ReadOnlyCollection<ContactEntry>(config.Contacts.ToArray());
        Fixes = new ReadOnlyCollection<FixAction>(FixRegistry.BuildFixes(config.Fixes)
            // Without a support address there is nobody to send the message to; "Collect logs" stays available.
            .Where(f => !string.IsNullOrWhiteSpace(config.Branding.SupportEmail) || !f.Command.Contains("{{SUPPORT_EMAIL}}", StringComparison.Ordinal))
            .ToList());
        PrimaryLink = Links.FirstOrDefault();
        _networkStatus = NetworkInfoProvider.GetCurrentStatus();
        InfoCard = new InfoCardViewModel(Environment.MachineName, null, null, TenantJoinType.Unknown, source);
        PasswordStatus = new PasswordStatusViewModel(new PasswordAgeResult(null, null, null), config.PasswordPolicy.NotifyDays, DateTimeOffset.UtcNow);
        if (config.FeatureFlags.ShowOtp)
        {
            OtpViewModel = new OtpMiniViewModel(userSettings);
            OtpViewModel.RequestDeleteAccount += OnOtpDeleteRequested;
        }
        LinkCommand = new RelayCommand<string>(OpenUrl);
        LocalSiteCommand = new RelayCommand<string>(OpenUrl);
        CopyTextCommand = new RelayCommand<string>(CopyToClipboard);
        OpenSettingsCommand = new RelayCommand<string>(OpenUrl);
        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(interactive: true), () => !IsRefreshing);

        // Fix tab
        RunSelectedFixCommand = new AsyncRelayCommand(RunSelectedFixAsync, () => CanRunFix);
        CancelFixCommand = new RelayCommand(CancelFix, () => IsFixRunning && !_isElevatedFixRunning);
        ToggleFixCommand = new RelayCommand(ToggleFix, () => (CanRunFix || IsFixRunning) && !_isElevatedFixRunning);
        ClearOutputCommand = new RelayCommand(ClearOutput);

        FixIssueCommand = new RelayCommand<HealthIssueRow>(FixIssue);
        GetHelpCommand = new RelayCommand(OpenHelp);
        EmailHelpCommand = new RelayCommand(EmailHelp);
        CopyHelpCommand = new RelayCommand(CopyHelp);

        FixesView = CreateFixesView();
        OverviewRows = new ReadOnlyCollection<InfoRow>(Array.Empty<InfoRow>());
        IdentityRows = new ReadOnlyCollection<InfoRow>(Array.Empty<InfoRow>());
        NetworkRows = new ReadOnlyCollection<InfoRow>(Array.Empty<InfoRow>());
        HealthRows = HealthCheckBuilder.BuildPlaceholder(_currentTenant, config.Health);
        DeviceRows = new ReadOnlyCollection<InfoRow>(Array.Empty<InfoRow>());
        UpdateIdentity(UserIdentity.FromEnvironment());
        PrimaryUpn = IdentityRows.FirstOrDefault(r => r.Label == "UPN")?.Value ?? Environment.UserName;

        ScheduleHealthRefresh();
    }

    /// <summary>
    /// Gets the active configuration used by the UI.
    /// </summary>
    public AppConfig Config { get; }

    /// <summary>
    /// Gets the identifier representing which file or fallback provided the config.
    /// </summary>
    public string ConfigSource { get; }

    /// <summary>
    /// Gets the product name displayed in the window header.
    /// </summary>
    public string ProductName { get; }

    /// <summary>
    /// Gets the user's zone, or an empty string when it isn't known.
    /// </summary>
    public string CurrentZone { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the line below the title: this computer and, when known, its site.
    /// </summary>
    public string HeaderSubtitle => HasZone ? $"{InfoCard.DeviceName} · {CurrentZone}" : InfoCard.DeviceName;

    /// <summary>
    /// Gets how this computer is managed, as the end of <see cref="HeaderSubtitle"/>.
    /// </summary>
    public string HeaderJoinType => InfoCard.ShowJoinType ? $" · {InfoCard.JoinTypeLabel}" : string.Empty;

    /// <summary>
    /// Gets the title in the window: the organization, or the product when no organization manages this computer.
    /// </summary>
    public string HeaderTitle => string.IsNullOrWhiteSpace(InfoCard.TenantName) ? ProductName : InfoCard.TenantName;

    /// <summary>
    /// Gets whether the zone is known.
    /// </summary>
    public bool HasZone => CurrentZone.Length > 0;

    /// <summary>
    /// Gets the ordered set of quick links displayed in the Links section.
    /// </summary>
    public IReadOnlyList<LinkEntry> Links { get; }

    /// <summary>
    /// Gets the filtered list of local site resources.
    /// </summary>
    public IReadOnlyList<LocalSite> LocalSites { get; private set; } = Array.Empty<LocalSite>();

    /// <summary>
    /// Gets the contacts rendered in the contacts panel.
    /// </summary>
    public IReadOnlyList<ContactEntry> Contacts { get; }

    /// <summary>
    /// Gets the fix actions exposed in the Fix tab.
    /// </summary>
    public IReadOnlyList<FixAction> Fixes { get; }

    /// <summary>
    /// Gets the highlighted link surfaced in the header.
    /// </summary>
    public LinkEntry? PrimaryLink { get; }

    /// <summary>
    /// Gets a value indicating whether a primary action link is available.
    /// </summary>
    public bool HasPrimaryLink => PrimaryLink is not null;

    /// <summary>
    /// Gets the command invoked when a main link is clicked.
    /// </summary>
    public ICommand LinkCommand { get; }

    /// <summary>
    /// Gets the command invoked when a local site link is clicked.
    /// </summary>
    public ICommand LocalSiteCommand { get; }

    /// <summary>
    /// Copies text to clipboard.
    /// </summary>
    public ICommand CopyTextCommand { get; }

    /// <summary>
    /// Opens OS settings or URLs.
    /// </summary>
    public ICommand OpenSettingsCommand { get; }

    /// <summary>
    /// Refreshes network and system information.
    /// </summary>
    public ICommand RefreshCommand { get; }

    /// <summary>
    /// Gets the caption of the refresh button.
    /// </summary>
    public string RefreshButtonText => _isRefreshing ? "Refreshing..." : "Refresh";

    /// <summary>
    /// Gets whether a refresh operation is in progress.
    /// </summary>
    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set
        {
            if (_isRefreshing != value)
            {
                _isRefreshing = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(RefreshButtonText));
            }
        }
    }

    /// <summary>
    /// Gets the header card model summarizing the tenant/device.
    /// </summary>
    public InfoCardViewModel InfoCard { get; private set; }

    /// <summary>
    /// Gets the password status summary.
    /// </summary>
    public PasswordStatusViewModel PasswordStatus { get; private set; }

    /// <summary>
    /// Gets the OTP mini view-model for the Codes tab.
    /// </summary>
    public OtpMiniViewModel? OtpViewModel { get; }

    /// <summary>
    /// Gets whether the one-time password tab is available.
    /// </summary>
    public bool ShowOtpTab => OtpViewModel is not null;

    /// <summary>
    /// Gets the main device details.
    /// </summary>
    public IReadOnlyList<InfoRow> DeviceRows { get; private set; }

    /// <summary>
    /// Gets the device and application details that are rarely needed.
    /// </summary>
    public IReadOnlyList<InfoRow> OverviewRows { get; private set; }

    /// <summary>
    /// Gets the identity detail rows.
    /// </summary>
    public IReadOnlyList<InfoRow> IdentityRows { get; private set; }

    /// <summary>
    /// Gets the network detail rows.
    /// </summary>
    public IReadOnlyList<InfoRow> NetworkRows { get; private set; }

    /// <summary>
    /// Gets the result of every health check.
    /// </summary>
    public IReadOnlyList<InfoRow> HealthRows { get; private set; }

    /// <summary>
    /// Gets the current network status.
    /// </summary>
    public NetworkStatus NetworkStatus
    {
        get => _networkStatus;
        private set
        {
            _networkStatus = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PrimaryIpv4));
            OnPropertyChanged(nameof(HasIpv4));
            OnPropertyChanged(nameof(NetworkCaption));
            OnPropertyChanged(nameof(VpnCaption));
            OnPropertyChanged(nameof(NetworkSummary));
        }
    }

    /// <summary>
    /// Primary UPN/email used for copy actions.
    /// </summary>
    public string? PrimaryUpn { get; private set; }

    /// <summary>
    /// Primary IPv4 used for copy actions.
    /// </summary>
    public string PrimaryIpv4 => NetworkStatus.Ipv4Address ?? "None";

    /// <summary>
    /// Gets whether there is an address to copy.
    /// </summary>
    public bool HasIpv4 => NetworkStatus.Ipv4Address is not null;

    /// <summary>
    /// Gets a value indicating whether identity data came from Microsoft Graph.
    /// </summary>
    public bool IdentityFromGraph { get; private set; }

    /// <summary>
    /// Gets the timestamp when data was last refreshed.
    /// </summary>
    public DateTime? LastUpdated
    {
        get => _lastUpdated;
        private set
        {
            _lastUpdated = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(LastUpdatedText));
            OnPropertyChanged(nameof(StatusLine));
        }
    }

    /// <summary>
    /// Gets a human-readable string for when data was last updated.
    /// </summary>
    public string LastUpdatedText =>
        _lastUpdated is { } at ? DescribeUpdate(at.ToLocalTime(), DateTime.Now) : string.Empty;

    private string DescribeUpdate(DateTime at, DateTime now) =>
        $"{(_isUsingCachedData ? "Last known, from" : "Updated")} {(at.Date == now.Date ? at.ToString("t") : at.ToString("g"))}";

    /// <summary>
    /// Gets whether the current data is from cache (offline mode).
    /// </summary>
    public bool IsUsingCachedData
    {
        get => _isUsingCachedData;
        private set
        {
            _isUsingCachedData = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(LastUpdatedText));
            OnPropertyChanged(nameof(StatusLine));
        }
    }

    /// <summary>
    /// Gets the label describing the identity source.
    /// </summary>
    public string IdentitySourceLabel => IdentityFromGraph || _identityFromCache ? "Work or school account" : "Windows account";

    /// <summary>
    /// Gets the caption expanding on the identity source.
    /// </summary>
    public string IdentitySourceCaption => IdentityFromGraph ? "From Microsoft Graph"
        : _identityFromCache ? "Saved from an earlier online check"
        : "From this Windows session";

    /// <summary>
    /// Gets whether to say that the password status is unavailable.
    /// </summary>
    public bool ShowPasswordUnavailable =>
        _passwordChecked && !PasswordStatus.IsValid && _currentTenant is { } tenant &&
        (tenant.DomainJoined || (tenant.AzureAdJoined && !string.IsNullOrWhiteSpace(Config.Auth.ClientId)));

    /// <summary>
    /// Gets the caption shown below the password headline.
    /// </summary>
    public string PasswordCaption => !PasswordStatus.IsValid && !_passwordChecked ? "Checking..." : PasswordStatus.StatusText;

    /// <summary>
    /// Gets whether a page for changing the password is configured.
    /// </summary>
    public bool HasPasswordChangeUrl => UrlLauncher.IsAllowedDestination(Config.PasswordPolicy.ChangeUrl ?? string.Empty);

    /// <summary>
    /// Gets whether to say that no account details are available.
    /// </summary>
    public bool ShowIdentityUnavailable => IdentityRows.Count == 0;

    /// <summary>
    /// Gets a value indicating whether any links are available.
    /// </summary>
    public bool HasLinks => Links.Count > 0;

    /// <summary>
    /// Gets a value indicating whether the Local Sites card should be shown.
    /// </summary>
    public bool HasLocalSites => Config.FeatureFlags.ShowLocalSites && LocalSites.Count > 0;

    /// <summary>
    /// Gets a value indicating whether contacts should be displayed.
    /// </summary>
    public bool HasContacts => Config.FeatureFlags.ShowContacts && Contacts.Count > 0;

    /// <summary>
    /// Gets the list of available themes.
    /// </summary>
    public IReadOnlyList<string> AvailableThemes => ThemeManager.AvailableThemes;

    /// <summary>
    /// Gets whether users can choose a theme.
    /// </summary>
    public bool ShowThemePicker => Config.FeatureFlags.ShowThemePicker;

    /// <summary>
    /// Gets or sets the currently selected theme.
    /// </summary>
    public string SelectedTheme
    {
        get => _selectedTheme;
        set
        {
            if (_selectedTheme != value && value != null)
            {
                _selectedTheme = value;
                ThemeManager.ApplyTheme(value);
                _userSettings.Theme = value;
                _userSettings.Save();

                // Enable/disable auto-switching based on selection
                if (string.Equals(value, "Auto", StringComparison.OrdinalIgnoreCase))
                {
                    App.EnableAutoTheme();
                }
                else
                {
                    App.DisableAutoTheme();
                }

                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// Updates the tenant context, refreshing overview and network rows.
    /// </summary>
    /// <param name="context">Tenant information detected at runtime.</param>
    public void UpdateTenant(TenantContext context)
    {
        _currentTenant = context;
        InfoCard = new InfoCardViewModel(Environment.MachineName, context.TenantId, context.TenantName, context.JoinType, ConfigSource);
        OverviewRows = BuildOverview(context);
        NetworkRows = BuildNetwork(NetworkStatus);
        UpdateCustomInfo();
        ScheduleHealthRefresh();
        OnPropertyChanged(nameof(InfoCard));
        OnPropertyChanged(nameof(HeaderTitle));
        OnPropertyChanged(nameof(HeaderJoinType));
        OnPropertyChanged(nameof(DeviceSummary));
        OnPropertyChanged(nameof(OverviewRows));
        OnPropertyChanged(nameof(NetworkRows));
        OnPropertyChanged(nameof(PrimaryIpv4));
    }

    /// <summary>
    /// Applies the latest password age data to the UI.
    /// </summary>
    /// <param name="status">Password age calculation result.</param>
    public void UpdatePasswordStatus(PasswordAgeResult status)
    {
        PasswordStatus = new PasswordStatusViewModel(status, Config.PasswordPolicy.NotifyDays, DateTimeOffset.UtcNow);
        OnPropertyChanged(nameof(PasswordStatus));
        OnPropertyChanged(nameof(PasswordCaption));
        UpdateAttention();
        OnPropertyChanged(nameof(HelpReport));
    }

    /// <summary>
    /// Gets the logo path or URL configured in branding.
    /// </summary>
    public string? LogoSource => Config.Branding.Logo;

    /// <summary>
    /// Gets whether a logo is configured.
    /// </summary>
    public bool HasLogo => !string.IsNullOrWhiteSpace(Config.Branding.Logo);

    /// <summary>
    /// Gets the logo width (0 = auto).
    /// </summary>
    public double LogoWidth => Config.Branding.LogoWidth > 0 ? Config.Branding.LogoWidth : double.NaN;

    /// <summary>
    /// Gets the logo height.
    /// </summary>
    public double LogoHeight => Config.Branding.LogoHeight > 0 ? Config.Branding.LogoHeight : 32;

    /// <summary>
    /// Gets the company name for branding.
    /// </summary>
    public string CompanyName => Config.Branding.CompanyName;

    /// <summary>
    /// Updates the identity rows from either Graph or environment data.
    /// </summary>
    /// <param name="identity">Identity payload to surface.</param>
    public void UpdateIdentity(UserIdentity identity) => UpdateIdentity(identity, fromCache: false);

    private void UpdateIdentity(UserIdentity identity, bool fromCache)
    {
        _identity = identity;
        _identityFromCache = fromCache;
        IdentityFromGraph = identity.IsGraphBacked;
        IdentityRows = BuildIdentity(identity);
        PrimaryUpn = identity.UserPrincipalName ?? identity.PrimaryEmail ?? Environment.UserName;
        UpdateCustomInfo();
        OnPropertyChanged(nameof(IdentityFromGraph));
        OnPropertyChanged(nameof(IdentitySourceLabel));
        OnPropertyChanged(nameof(IdentitySourceCaption));
        OnPropertyChanged(nameof(IdentityRows));
        OnPropertyChanged(nameof(PrimaryUpn));
        OnPropertyChanged(nameof(HelpReport));
        OnPropertyChanged(nameof(ShowIdentityUnavailable));
    }

    /// <summary>
    /// Gets or sets the online or directory lookup for password and identity.
    /// The argument says whether the lookup may show a sign-in window.
    /// </summary>
    internal Func<bool, Task<StatusLookupResult>>? StatusLookup { get; set; }

    /// <summary>Raised on the UI thread after a password lookup finished.</summary>
    internal event EventHandler? PasswordStatusRefreshed;

    /// <summary>
    /// Refreshes network, health, password and identity information.
    /// </summary>
    /// <param name="interactive">Whether a sign-in window may be shown when silent sign-in fails.</param>
    internal async Task RefreshAsync(bool interactive)
    {
        if (_disposed)
            return;

        if (IsRefreshing)
        {
            // The running refresh may have read the network before it changed, so check once more afterwards.
            _refreshAgain = true;
            return;
        }

        IsRefreshing = true;
        try
        {
            NetworkStatus = await Task.Run(NetworkInfoProvider.GetCurrentStatus);
            NetworkRows = BuildNetwork(NetworkStatus);
            OnPropertyChanged(nameof(NetworkRows));
            UpdateCustomInfo();
            ScheduleHealthRefresh(force: interactive);

            if (StatusLookup is { } lookup)
            {
                await ApplyLookupAsync(await lookup(interactive));
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Refresh failed", ex);
            await ApplyLookupAsync(new StatusLookupResult(new PasswordAgeResult(null, null, null), null));
        }
        finally
        {
            IsRefreshing = false;
        }

        if (_refreshAgain)
        {
            _refreshAgain = false;
            await RefreshAsync(interactive: false);
        }
    }

    private bool _refreshAgain;
    private DateTimeOffset? _passwordCheckedUtc;

    // A failed lookup must never replace the last known status with "unavailable".
    internal async Task ApplyLookupAsync(StatusLookupResult result)
    {
        if (_disposed)
            return;

        _passwordChecked = true;
        var known = PasswordStatus.Result;
        var knownIsRecent = !(_passwordCheckedUtc < DateTimeOffset.UtcNow - CacheService.CacheTtl);
        var current = !result.Password.HasData ? known
            : knownIsRecent ? PasswordAgeResult.PreferExact(known, result.Password)
            : result.Password;

        // An estimate does not confirm an earlier answer from the domain, so that answer keeps its age.
        var confirmed = result.Password.HasData && ReferenceEquals(current, result.Password);
        UpdatePasswordStatus(current);
        if (result.Identity is not null)
        {
            UpdateIdentity(result.Identity);
        }

        if (confirmed)
        {
            _passwordCheckedUtc = DateTimeOffset.UtcNow;
        }

        if (confirmed || !known.HasData)
        {
            IsUsingCachedData = false;
            LastUpdated = DateTime.UtcNow;
        }
        else
        {
            IsUsingCachedData = true;
        }

        if (result.Password.HasData || result.Identity is not null)
        {
            await SaveToCacheAsync();
        }

        PasswordStatusRefreshed?.Invoke(this, EventArgs.Empty);
    }

    private static void OpenUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        UrlLauncher.Open(url);
    }

    private void CopyToClipboard(string? text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            _ = ShowNoticeAsync(TryCopy(text) ? "Copied" : "Couldn't copy. Try again.");
        }
    }

    private static bool TryCopy(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("Clipboard copy failed", ex);
            return false;
        }
    }

    private ReadOnlyCollection<InfoRow> BuildOverview(TenantContext ctx)
    {
        var rows = new List<InfoRow>
        {
            new("Join state", InfoCardViewModel.DescribeJoinType(ctx.JoinType)),
            new("Tenant ID", ctx.TenantId ?? "Unknown"),
            new("App version", AppVersion),
            new("Configuration", DescribeConfigSource())
        };

        return new ReadOnlyCollection<InfoRow>(rows);
    }

    private static string AppVersion =>
        Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "Unknown";

    private string DescribeConfigSource()
    {
        var source = ConfigSource == "embedded-default" ? "Built-in defaults" : ConfigSource;
        if (HasConfigPolicy)
        {
            source += " and company policy";
        }

        return ConfigProblemCount switch
        {
            0 => source,
            1 => $"{source} (1 problem; see the log)",
            _ => $"{source} ({ConfigProblemCount} problems; see the log)"
        };
    }

    /// <summary>
    /// Gets or sets whether Group Policy or Intune sets part of the configuration.
    /// </summary>
    internal bool HasConfigPolicy { get; set; }

    /// <summary>
    /// Gets or sets how many mistakes the configuration contains.
    /// </summary>
    internal int ConfigProblemCount { get; set; }

    private ReadOnlyCollection<InfoRow> BuildDeviceRows(TenantContext ctx)
    {
        var rows = new List<InfoRow>
        {
            new("Computer", Environment.MachineName),
            new("User", Environment.UserName),
            new("Domain", Environment.UserDomainName)
        };

        if (!string.IsNullOrWhiteSpace(ctx.TenantName))
        {
            rows.Add(new("Tenant", ctx.TenantName));
        }

        rows.AddRange(_customRows);

        return new ReadOnlyCollection<InfoRow>(rows);
    }

    private static ReadOnlyCollection<InfoRow> BuildNetwork(NetworkStatus network)
    {
        var rows = new List<InfoRow>
        {
            new("Connection", network.ConnectionType),
            new("Adapter", network.AdapterName ?? "None"),
            new("IPv4", network.Ipv4Address ?? "None"),
            new("VPN", network.IsVpn ? "Connected" : "Not connected")
        };
        if (network.ConnectionType == "Wi-Fi")
        {
            rows.Insert(1, new("Wi-Fi name", network.Ssid ?? "Unknown"));
        }

        return new ReadOnlyCollection<InfoRow>(rows);
    }

    /// <summary>
    /// Runs an action on the UI thread without blocking the caller thread.
    /// </summary>
    private void RunOnUiThread(Action action)
    {
        if (_uiContext is null || ReferenceEquals(SynchronizationContext.Current, _uiContext))
        {
            action();
            return;
        }

        _uiContext.Post(_ => action(), null);
    }

    private static ReadOnlyCollection<InfoRow> BuildIdentity(UserIdentity identity)
    {
        var aliasText = identity.Aliases.Count switch
        {
            0 => "None",
            <= 4 => string.Join(Environment.NewLine, identity.Aliases),
            _ => string.Join(Environment.NewLine, identity.Aliases.Take(4)) + Environment.NewLine + $"(+{identity.Aliases.Count - 4} more)"
        };

        var phoneLines = new List<string>();
        if (!string.IsNullOrWhiteSpace(identity.MobilePhone))
        {
            phoneLines.Add(identity.MobilePhone!);
        }
        if (identity.BusinessPhones.Count > 0)
        {
            phoneLines.AddRange(identity.BusinessPhones);
        }
        var phoneText = phoneLines.Count == 0 ? "None" : string.Join(Environment.NewLine, phoneLines);

        var rows = new List<InfoRow>
        {
            new("Display name", identity.DisplayName),
            new("UPN", identity.UserPrincipalName ?? "Unknown"),
            new("Email", identity.PrimaryEmail ?? "Unknown"),
            new("Job title", identity.JobTitle ?? "Not set"),
            new("Department", identity.Department ?? "Not set"),
            new("Office", identity.OfficeLocation ?? "Not set"),
            new("Phone", phoneText),
            new("Aliases", aliasText)
        };

        return new ReadOnlyCollection<InfoRow>(rows);
    }

    /// <summary>
    /// Loads cached data and applies it to the view model.
    /// Returns true if cache was loaded successfully.
    /// </summary>
    public async Task<bool> LoadFromCacheAsync()
    {
        // Only account data is cached. Device, tenant and network are always read live.
        var cache = await CacheService.LoadAsync();
        if (cache == null)
        {
            return false;
        }

        // The account can be saved without a new password status, so the password keeps its own age.
        if (cache.PasswordStatus is { } password &&
            !(password.CheckedUtc < DateTimeOffset.UtcNow - CacheService.CacheTtl))
        {
            // Caches written by earlier versions have no expiry date, only a day count that goes stale.
            DateTimeOffset? lastChanged = password.LastChangedUtc is { } changed ? new DateTimeOffset(changed.ToUniversalTime()) : null;
            var expires = password.ExpiresUtc
                ?? (password is { NeverExpires: false, PolicyDays: > 0 } ? lastChanged?.AddDays(password.PolicyDays.Value) : null);
            if (password.NeverExpires || password.MustChange || expires is not null)
            {
                UpdatePasswordStatus(new PasswordAgeResult(lastChanged, password.PolicyDays,
                    expires is { } e ? PasswordAgeResult.DaysUntil(e, DateTimeOffset.UtcNow) : null, password.NeverExpires)
                {
                    ExpiresUtc = expires,
                    MustChange = password.MustChange,
                    // Earlier versions trusted the cloud flag of synced accounts, so their answers are not exact.
                    IsEstimated = password.IsEstimated || password.CheckedUtc is null
                });
                IsUsingCachedData = true;
                _passwordCheckedUtc = password.CheckedUtc ?? new DateTimeOffset(cache.LastUpdated.ToUniversalTime());
                LastUpdated = _passwordCheckedUtc.Value.UtcDateTime;
            }
        }

        if (cache.Identity is { Upn: not (null or "Unknown") } cached)
        {
            UpdateIdentity(new UserIdentity(
                cached.DisplayName ?? "Unknown",
                cached.Upn,
                cached.Email is "Unknown" ? null : cached.Email,
                Array.Empty<string>(),
                null, null, null, null,
                Array.Empty<string>(),
                IsGraphBacked: false), fromCache: true);
        }

        Logger.Info($"Cache applied (from {cache.LastUpdated:g})");
        return true;
    }

    /// <summary>
    /// Saves current state to cache for offline access.
    /// </summary>
    public async Task SaveToCacheAsync()
    {
        var password = PasswordStatus.Result;
        await CacheService.SaveAsync(new CachedData
        {
            LastUpdated = DateTime.UtcNow,
            PasswordStatus = !password.HasData ? null : new CachedPasswordStatus
            {
                DaysLeft = PasswordStatus.DaysLeft,
                PolicyDays = password.PolicyDays,
                LastChangedUtc = password.LastChangedUtc?.UtcDateTime,
                NeverExpires = password.NeverExpires,
                ExpiresUtc = password.ExpiresUtc,
                MustChange = password.MustChange,
                IsEstimated = password.IsEstimated,
                CheckedUtc = _passwordCheckedUtc ?? DateTimeOffset.UtcNow
            },
            Identity = !IdentityFromGraph && !_identityFromCache ? null : new CachedIdentity
            {
                DisplayName = _identity?.DisplayName,
                Upn = _identity?.UserPrincipalName,
                Email = _identity?.PrimaryEmail
            }
        });
    }

    /// <summary>
    /// Cancels background work and releases resources held by the view model.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            _healthRefreshCancellation?.Cancel();
        }
        catch
        {
            // ignore
        }

        _healthRefreshCancellation?.Dispose();
        _healthRefreshCancellation = null;

        try
        {
            _fixCancellation?.Cancel();
        }
        catch
        {
            // ignore
        }

        _fixCancellation?.Dispose();
        _fixCancellation = null;

        if (OtpViewModel is not null)
        {
            OtpViewModel.RequestDeleteAccount -= OnOtpDeleteRequested;
            OtpViewModel.Dispose();
        }
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private void OnOtpDeleteRequested(object? sender, Account account)
    {
        var result = MessageBox.Show(
            $"Remove account '{account.Issuer} - {account.Label}'?",
            "InformationBox",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result == MessageBoxResult.Yes)
        {
            OtpViewModel?.DeleteAccount(account);
        }
    }
}
