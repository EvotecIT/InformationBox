using InformationBox.Config;
using InformationBox.Services;
using InformationBox.UI.ViewModels;
using Xunit;

namespace InformationBox.Tests;

/// <summary>
/// Covers refreshing, saved data, configuration files and startup options.
/// </summary>
[Collection("Cache file")]
public class RefreshAndConfigTests
{
    private static readonly PasswordAgeResult Failed = new(null, null, null);

    private static PasswordAgeResult Expiring(int days) =>
        PasswordAgeResult.FromExpiry(null, null, DateTimeOffset.UtcNow.AddDays(days), false, DateTimeOffset.UtcNow);

    [Fact]
    public async Task FailedLookup_KeepsTheLastKnownStatus_AndSaysSo()
    {
        using var folder = new TempFolder();
        using var cache = CacheService.UseCustomCachePath(folder.File("cache.json"));
        using var vm = folder.CreateViewModel();
        vm.UpdateTenant(DomainJoined);

        await vm.ApplyLookupAsync(new StatusLookupResult(Failed, null));
        Assert.True(vm.ShowPasswordUnavailable);

        await vm.ApplyLookupAsync(new StatusLookupResult(Expiring(9), null));
        Assert.False(vm.ShowPasswordUnavailable);
        Assert.False(vm.IsUsingCachedData);

        await vm.ApplyLookupAsync(new StatusLookupResult(Failed, null));
        Assert.Equal(9, vm.PasswordStatus.DaysLeft);
        Assert.True(vm.IsUsingCachedData);
        Assert.StartsWith("Last known", vm.LastUpdatedText);
        Assert.False(vm.ShowPasswordUnavailable);
    }

    [Fact]
    public async Task Refresh_LooksUpThePassword_AndSurvivesErrors()
    {
        using var folder = new TempFolder();
        using var cache = CacheService.UseCustomCachePath(folder.File("cache.json"));
        using var vm = folder.CreateViewModel();
        var prompts = new List<bool>();
        vm.StatusLookup = interactive =>
        {
            prompts.Add(interactive);
            return prompts.Count == 1
                ? Task.FromResult(new StatusLookupResult(Expiring(5), null))
                : throw new InvalidOperationException("offline");
        };

        await vm.RefreshAsync(interactive: true);
        await vm.RefreshAsync(interactive: false);

        Assert.Equal(new[] { true, false }, prompts);
        Assert.Equal(5, vm.PasswordStatus.DaysLeft);
        Assert.False(vm.IsRefreshing);
    }

    [Fact]
    public async Task SavedStatus_IsRecalculated_AndNeverReplacesTheLiveTenant()
    {
        using var folder = new TempFolder();
        using var cache = CacheService.UseCustomCachePath(folder.File("cache.json"));
        await CacheService.SaveAsync(new CachedData
        {
            PasswordStatus = new CachedPasswordStatus { DaysLeft = 40, ExpiresUtc = DateTimeOffset.UtcNow.AddDays(4) }
        });

        using var vm = folder.CreateViewModel();
        vm.UpdateTenant(DomainJoined);
        Assert.True(await vm.LoadFromCacheAsync());

        Assert.Equal(4, vm.PasswordStatus.DaysLeft);
        Assert.Equal(TenantJoinType.DomainJoined, vm.InfoCard.JoinType);
        Assert.True(vm.IsUsingCachedData);
    }

    [Fact]
    public void Features_FollowTheConfiguration()
    {
        using var folder = new TempFolder();
        using var vm = folder.CreateViewModel(new AppConfig
        {
            FeatureFlags = new FeatureFlags { ShowOtp = false, ShowHealth = false, ShowHelp = false },
            Links = new[] { new LinkEntry { Name = "Guide", Section = LinkSection.Help }, new LinkEntry { Name = "Portal" } }
        });

        Assert.False(vm.ShowOtpTab);
        Assert.False(vm.ShowHealthTab);
        Assert.False(File.Exists(folder.File("vault.authimo")));
        Assert.Equal("Portal", Assert.Single(vm.Links).Name);
        Assert.DoesNotContain(vm.Fixes, f => f.Id == "email-logs");
        Assert.Contains(vm.Fixes, f => f.Id == "collect-logs");
    }

    [Fact]
    public void ActionList_IsGroupedAndSearchable()
    {
        using var folder = new TempFolder();
        using var vm = folder.CreateViewModel();
        Assert.Equal(vm.Fixes.Count, vm.FixesView.Cast<object>().Count());
        Assert.Contains(vm.FixesView.Groups.Cast<System.Windows.Data.CollectionViewGroup>(), g => (string)g.Name == "Microsoft Teams");

        vm.FixSearchText = "flush dns";
        Assert.Equal("flush-dns", Assert.Single(vm.FixesView.Cast<Config.Fixes.FixAction>()).Id);
    }

    [Fact]
    public async Task TenantOverride_KeepsPropertiesItDoesNotMention()
    {
        using var folder = new TempFolder();
        var path = folder.File("config.json");
        await File.WriteAllTextAsync(path, """
            {
              // comments and nulls are allowed
              "links": null,
              "Branding": { "productName": "Shared", "supportEmail": "it@example.com", "logo": null },
              "passwordPolicy": { "onPremDays": 60 },
              "contacts": [ null, { "label": "Desk" } ],
              "tenantOverrides": {
                "TENANT-1": { "branding": { "ProductName": "Branch" }, "layout": { "trayOnly": true } }
              },
            }
            """);

        var loaded = await new ConfigLoader(new[] { path }).LoadAsync();
        var merged = ConfigMerger.Merge(loaded.Config, "tenant-1");

        Assert.False(loaded.SkippedCandidate);
        Assert.Equal("Branch", merged.Branding.ProductName);
        Assert.Equal("it@example.com", merged.Branding.SupportEmail);
        Assert.Equal(60, merged.PasswordPolicy.OnPremDays);
        Assert.True(merged.Layout.TrayOnly);
        Assert.Empty(merged.Links);
        Assert.Single(merged.Contacts);
    }

    [Fact]
    public async Task BrokenConfiguration_FallsBackAndIsReported()
    {
        using var folder = new TempFolder();
        var path = folder.File("config.json");
        await File.WriteAllTextAsync(path, "{ \"branding\": ");
        var loaded = await new ConfigLoader(new[] { path }).LoadAsync();

        Assert.Equal("embedded-default", loaded.Source);
        Assert.True(loaded.SkippedCandidate);
    }

    [Fact]
    public async Task BuiltInDefaults_ShowNoPlaceholderLinksOrContacts()
    {
        var config = (await new ConfigLoader(Array.Empty<string>()).LoadAsync()).Config;
        Assert.Empty(config.Links);
        Assert.Empty(config.Contacts);
        Assert.Empty(config.LocalSites);
        Assert.Empty(config.Zones);
        Assert.Empty(config.Branding.SupportEmail);
    }

    [Fact]
    public async Task ExampleConfiguration_Loads()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "config.example.json");
        var loaded = await new ConfigLoader(new[] { path }).LoadAsync();
        Assert.Equal(path, loaded.Source);
        Assert.Equal(3, loaded.Config.Links.Count);
    }

    [Fact]
    public void ConfigurationScript_SetsPermissionsTheAppAccepts()
    {
        var script = System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Install-Configuration.ps1"));
        var descriptors = System.Text.RegularExpressions.Regex.Matches(script, "'(O:BA[^']+)'");
        Assert.Equal(2, descriptors.Count);
        foreach (System.Text.RegularExpressions.Match descriptor in descriptors)
        {
            var security = new System.Security.AccessControl.DirectorySecurity();
            security.SetSecurityDescriptorSddlForm(descriptor.Groups[1].Value);
            Assert.True(ProtectedMachineConfig.HasPrivilegedOwnerAndWriters(security));
        }
    }

    [Fact]
    public void StartupOptions_ReadSwitches()
    {
        Assert.Equal(new StartupOptions(true, @"C:\a b.json"), StartupOptions.Parse(new[] { "--Minimized", "--config", @"C:\a b.json" }));
        Assert.Equal(new StartupOptions(false, null), StartupOptions.Parse(new[] { "--config" }));
    }

    [Fact]
    public void SecondStart_IsRefused_AndOpensTheFirst()
    {
        var name = $@"Local\InformationBox.Test.{Guid.NewGuid():N}";
        using var shown = new ManualResetEventSlim();
        using (var first = SingleInstance.Acquire(name))
        {
            Assert.NotNull(first);
            first.ShowRequested += shown.Set;
            Assert.Null(SingleInstance.Acquire(name));
            SingleInstance.ShowExisting(name);
            Assert.True(shown.Wait(TimeSpan.FromSeconds(5)));
        }

        using var next = SingleInstance.Acquire(name);
        Assert.NotNull(next);
    }

    [Fact]
    public void CopiedCodes_AreMarkedAsExcludedFromClipboardHistory()
    {
        var data = SecretClipboard.CreateData("123456");
        Assert.Equal("123456", data.GetData(System.Windows.DataFormats.UnicodeText));
        Assert.True(data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing"));
        Assert.True(data.GetDataPresent("CanIncludeInClipboardHistory"));
    }

    private static readonly TenantContext DomainJoined =
        new(null, null, "corp.example.com", TenantJoinType.DomainJoined, false, false, true);

    private sealed class TempFolder : IDisposable
    {
        private readonly string _path = Directory.CreateTempSubdirectory("ibx_").FullName;

        public string File(string name) => Path.Combine(_path, name);

        public MainViewModel CreateViewModel(AppConfig? config = null)
        {
            var settings = UserSettings.Load(File("settings.json"));
            settings.OtpVaultPath = File("vault.authimo");
            return new MainViewModel(config ?? new AppConfig { Health = new HealthOptions { PingTargets = Array.Empty<HealthEndpoint>() } },
                "test", settings, false);
        }

        public void Dispose() => Directory.Delete(_path, recursive: true);
    }
}
