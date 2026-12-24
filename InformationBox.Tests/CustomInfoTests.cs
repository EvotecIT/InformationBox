using System.Diagnostics;
using InformationBox.Config;
using InformationBox.Services;
using InformationBox.UI.ViewModels;
using Microsoft.Win32;
using Xunit;

namespace InformationBox.Tests;

/// <summary>
/// Covers the zone, the organization's own rows and the support text.
/// </summary>
public class CustomInfoTests
{
    private static readonly ZoneMapping[] Zones =
    {
        new() { Domain = "example.com", Zone = "Global" },
        new() { Domain = "Branch.example.com", Zone = "Branch" },
        new() { Domain = "", Zone = "Never" }
    };

    [Theory]
    [InlineData("user@example.com", null, "Global")]
    [InlineData("user@BRANCH.example.com", "example.com", "Branch")] // The sign-in domain comes first.
    [InlineData("user@lab.branch.example.com", null, "Branch")] // The most specific entry wins.
    [InlineData("user@other.test", "branch.example.com", "Branch")]
    [InlineData("user@notexample.com", null, "")]
    [InlineData(null, null, "")]
    public void Zone_FollowsTheDomain(string? upn, string? windowsDomain, string expected) =>
        Assert.Equal(expected, ZoneResolver.Resolve(new AppConfig { Zones = Zones }, ZoneResolver.GetDomains(upn, windowsDomain)));

    [Fact]
    public void Zone_SetOnTheComputerWins_AndFallbackComesLast()
    {
        var domains = new[] { "example.com" };
        Assert.Equal("Lab", ZoneResolver.Resolve(new AppConfig { Zones = Zones, Zone = new InfoField { Value = "Lab" } }, domains));
        var config = new AppConfig { Zones = Zones, Zone = new InfoField { Fallback = "Other" } };
        Assert.Equal("Global", ZoneResolver.Resolve(config, domains));
        Assert.Equal("Other", ZoneResolver.Resolve(config, new[] { "other.test" }));
    }

    [Fact]
    public void Field_ReadsTheRegistryAndTranslatesTheValue()
    {
        var path = $@"Software\InformationBox.Tests\{Guid.NewGuid():N}";
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(path))
            {
                key.SetValue("Shared", 1);
                key.SetValue("Owner", "Finance");
            }

            var shared = new InfoField
            {
                RegistryKey = $@"HKCU\{path}",
                RegistryValue = "Shared",
                Value = "unused",
                Map = new Dictionary<string, string> { ["1"] = "Shared" }
            };
            Assert.Equal("Shared", InfoFieldReader.Read(shared));
            Assert.Equal("Finance", InfoFieldReader.Read(shared with { RegistryValue = "owner" }));
            Assert.Equal("unused", InfoFieldReader.Read(shared with { RegistryValue = "Missing" }));
            Assert.Null(InfoFieldReader.Read(new InfoField { RegistryKey = @"HKCR\.txt" }));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public async Task Window_ShowsWhatTheConfigurationDefines()
    {
        var folder = Directory.CreateTempSubdirectory("InformationBox").FullName;
        var path = Path.Combine(folder, "config.json");
        await File.WriteAllTextAsync(path, """
            {
              "featureFlags": { "showOtp": false },
              "zones": [ { "domain": "branch.example.com", "zone": "Branch" } ],
              "zone": { "label": "Site" },
              "localSites": [
                { "label": "Everyone", "url": "https://example.com" },
                { "label": "Only branch", "url": "https://branch.example.com", "zone": "branch" }
              ],
              "infoRows": [
                { "label": "Device type", "value": "yes", "map": { "Yes": "Shared" } },
                { "label": "Empty", "environmentVariable": "INFORMATIONBOX_NOT_SET" },
                { "label": "Owner", "environmentVariable": "INFORMATIONBOX_NOT_SET", "fallback": "Not assigned" }
              ],
              "tenantOverrides": { "tenant-1": { "supportInfo": { "title": "Hours", "text": "8 to 16\n" } } }
            }
            """);
        try
        {
            var config = ConfigMerger.Merge((await new ConfigLoader(new[] { path }).LoadAsync()).Config, "tenant-1");
            using var model = new MainViewModel(config, "test", UserSettings.Load(Path.Combine(folder, "settings.json")), isProcessElevated: false);
            model.UpdateTenant(TenantContext.Unknown);
            Assert.False(model.HasZone);
            Assert.Equal("Everyone", Assert.Single(model.LocalSites).Label);

            // The online lookup can be the first to know the sign-in name.
            model.UpdateIdentity(UserIdentity.FromEnvironment() with { UserPrincipalName = "user@branch.example.com" });
            Assert.Equal(2, model.LocalSites.Count);
            Assert.EndsWith("Branch", model.HeaderSubtitle);
            Assert.Equal(
                new[] { ("Site", "Branch"), ("Device type", "Shared"), ("Owner", "Not assigned") },
                model.StatusDeviceRows.TakeLast(3).Select(row => (row.Label, row.Value!)));
            Assert.Contains("Device type: Shared", model.HelpReport);
            Assert.True(model.HasSupportInfo);
            Assert.Equal("8 to 16", model.SupportInfoText);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void SignInName_MatchesWindows()
    {
        using var whoami = Process.Start(new ProcessStartInfo("whoami.exe", "/upn")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        })!;
        var expected = whoami.StandardOutput.ReadToEnd().Trim();
        whoami.WaitForExit();
        if (whoami.ExitCode == 0 && SignInName.TryGet() is { } actual)
        {
            Assert.Equal(expected, actual, ignoreCase: true);
        }
        else if (whoami.ExitCode != 0)
        {
            Assert.Null(SignInName.TryGet()); // Local accounts have no such name.
        }
    }
}
