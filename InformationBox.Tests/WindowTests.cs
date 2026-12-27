using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Xml.Linq;
using InformationBox.Config;
using InformationBox.Services;
using InformationBox.UI.ViewModels;
using Xunit;

namespace InformationBox.Tests;

/// <summary>
/// Covers the window: its tabs, shortcuts and what Home says first.
/// </summary>
public sealed class WindowTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("InformationBox").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void EveryTab_ShowsItsDataWithoutBindingErrors() => OtpWorkflowTests.OnSta(() =>
    {
        PresentationTraceSources.Refresh();
        var errors = new StringWriter();
        using var listener = new TextWriterTraceListener(errors);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        using var model = CreateModel();
        model.UpdatePasswordStatus(new PasswordAgeResult(null, 90, 2) { ExpiresUtc = DateTimeOffset.UtcNow.AddDays(2) });
        var window = CreateWindow(model);
        try
        {
            var root = (FrameworkElement)window.Content;
            var tabs = (System.Windows.Controls.TabControl)window.FindName("MainTabs");
            for (var i = 0; i < tabs.Items.Count; i++)
            {
                tabs.SelectedIndex = i;
                model.SelectedFix = model.Fixes[0];
                root.Measure(new System.Windows.Size(640, 420));
                root.Arrange(new Rect(0, 0, 640, 420));
                root.UpdateLayout();
                foreach (var section in OtpWorkflowTests.Descendants(root).OfType<Expander>())
                {
                    section.IsExpanded = true;
                }

                OtpWorkflowTests.PumpDispatcher();
            }

            listener.Flush();
            Assert.Empty(errors.ToString());
            Assert.Equal(new[] { "Home", "Fix", "Support", "Codes" }, tabs.Items.Cast<TabItem>().Select(t => t.Header));
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
            window.ForceClose();
        }
    });

    [Fact]
    public void Shortcuts_OpenTabsAndHideTheWindow() => OtpWorkflowTests.OnSta(() =>
    {
        using var model = CreateModel(new FeatureFlags { ShowOtp = false });
        var window = CreateWindow(model);
        window.MinimizeToTrayOnClose = true;
        try
        {
            OtpWorkflowTests.PumpDispatcher();
            Assert.True(window.HandleShortcut(Key.D3, ModifierKeys.Control));
            Assert.True(model.IsSupportSelected);
            window.HandleShortcut(Key.D4, ModifierKeys.Control); // Codes is turned off, so nothing changes.
            Assert.True(model.IsSupportSelected);
            Assert.True(window.HandleShortcut(Key.F, ModifierKeys.Control));
            Assert.True(model.IsFixSelected);
            Assert.False(window.HandleShortcut(Key.D1, ModifierKeys.None));
            Assert.True(window.HandleShortcut(Key.Escape, ModifierKeys.None));
            Assert.Equal(WindowState.Minimized, window.WindowState);
        }
        finally
        {
            window.ForceClose();
        }
    });

    [Fact]
    public async Task Home_ListsThePasswordWithTheOtherProblems()
    {
        using var model = CreateModel(new FeatureFlags { ShowOtp = false });
        await model.HealthCheck;
        model.ApplyIssues(new[] { new InfoRow("Disk", "Low", new HealthIssue("disk", "Full", "Clean")) }, completed: true);
        Assert.Equal("1 thing needs your attention", model.AttentionTitle);

        model.UpdatePasswordStatus(new PasswordAgeResult(null, 90, 2) { ExpiresUtc = DateTimeOffset.UtcNow.AddDays(2) });
        Assert.Equal(new[] { "password", "disk" }, model.AttentionRows.Select(r => r.Issue.Id));
        Assert.Equal("https://aka.ms/sspr", model.AttentionRows[0].Issue.SettingsUrl);
        Assert.Single(model.Issues); // The password has its own daily reminder, so it is not announced twice.

        model.UpdatePasswordStatus(new PasswordAgeResult(null, 90, 60) { ExpiresUtc = DateTimeOffset.UtcNow.AddDays(60) });
        model.ApplyIssues(Array.Empty<InfoRow>(), completed: true);
        Assert.True(model.ShowNoIssues);
    }

    [Fact]
    public void EveryTheme_DefinesTheSameColors()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        string[] Keys(string file) => XDocument.Load(file).Root!.Elements().Attributes(x + "Key").Select(a => a.Value).Order().ToArray();
        var themes = Directory.GetFiles(Path.Combine(ConfigFilesTests.SourceFolder(), "..", "InformationBox", "Themes"), "*.xaml");
        var expected = Keys(themes.Single(t => t.EndsWith("Light.xaml", StringComparison.Ordinal)));

        Assert.Equal(7, themes.Length);
        Assert.All(themes, theme => Assert.Equal(expected, Keys(theme)));
    }

    private static MainWindow CreateWindow(MainViewModel model)
    {
        var window = new MainWindow { DataContext = model };
        window.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/InformationBox;component/Themes/Light.xaml", UriKind.Relative)
        });
        return window;
    }

    private MainViewModel CreateModel(FeatureFlags? flags = null)
    {
        var settings = UserSettings.Load(Path.Combine(_folder, "settings.json"));
        settings.OtpVaultPath = Path.Combine(_folder, "vault.authimo");
        return new MainViewModel(new AppConfig
        {
            FeatureFlags = flags ?? new FeatureFlags(),
            Health = new HealthOptions { PingTargets = Array.Empty<HealthEndpoint>() },
            PasswordPolicy = new PasswordPolicy { ChangeUrl = "https://aka.ms/sspr" },
            Links = new[] { new LinkEntry { Name = "Portal", Url = "https://portal.example.com" } },
            LocalSites = new[] { new LocalSite { Label = "Intranet", Url = "https://intranet.example.com" } },
            Contacts = new[] { new ContactEntry { Label = "Desk", Email = "desk@example.com" } },
            SupportInfo = new SupportInfo { Text = "Open 8-17" }
        }, "test", settings, isProcessElevated: false);
    }
}
