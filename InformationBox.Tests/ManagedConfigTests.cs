using InformationBox.Config;
using InformationBox.Config.Fixes;
using InformationBox.Services;
using InformationBox.UI.ViewModels;
using Microsoft.Win32;
using Xunit;

namespace InformationBox.Tests;

/// <summary>
/// Covers how files, policies and mistakes affect the configuration in use.
/// </summary>
public sealed class ManagedConfigTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("InformationBox").FullName;
    private readonly string _key = $@"Software\InformationBox.Tests.{Guid.NewGuid():N}";

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);
    }

    [Fact]
    public async Task ShortFile_KeepsTheBuiltInDefaults()
    {
        var defaults = (await new ConfigLoader(Array.Empty<string>()).LoadAsync()).Config;
        var result = await new ConfigLoader(new[] { Write("""{ "branding": { "productName": "Desk" }, "health": { "cacheSeconds": 5 } }""") }).LoadAsync();

        Assert.Empty(result.Problems);
        Assert.Equal(defaults.Branding with { ProductName = "Desk" }, result.Config.Branding);
        Assert.Equal(defaults.PasswordPolicy, result.Config.PasswordPolicy);
        Assert.Equal(2, result.Config.Health.PingTargets.Count);
    }

    [Fact]
    public async Task Mistakes_AreReportedAndCostOnlyTheirOwnSetting()
    {
        var result = await ConfigLoader.ForCheck(Write("""
            {
              "$schema": "config.schema.json",
              "brandin": { },
              "branding": { "productName": "Desk", "logoHeight": "tall", "theme": "Drak" },
              "links": [
                null,
                { "name": "Help", "url": "https://example.com", "section": "Suport" },
                { "name": "Broken", "url": "example.com" },
                "text"
              ],
              "contacts": { "label": "Desk" },
              "zone": { "registryKey": "HKCR\\.txt" },
              "fixes": [ { "id": "flush-dns", "command": "calc" }, { "id": "flush-dns" }, { "id": "none" } ],
              "tenantOverrides": { "contoso": { "featureFlags": { "showOtp": "no" } } },
              "security": { "allowElevation": true }
            }
            """)).LoadAsync();

        Assert.Equal(
            new[]
            {
                "brandin", "branding.logoHeight", "branding.theme", "contacts", "fixes[0].command", "fixes[1].id", "fixes[2].id",
                "links[1].section", "links[1].url", "links[3]", "security", "tenantOverrides.contoso",
                "tenantOverrides.contoso.featureFlags.showOtp", "zone.registryKey"
            },
            result.Problems.Select(p => p.Setting).Order(StringComparer.Ordinal));
        Assert.Contains("Did you mean \"branding\"?", result.Problems.Single(p => p.Setting == "brandin").Message);
        Assert.Contains("Support, Apps", result.Problems.Single(p => p.Setting == "links[1].section").Message);
        Assert.Equal("Desk", result.Config.Branding.ProductName);
        Assert.Equal(40, result.Config.Branding.LogoHeight);
        Assert.Equal(new[] { "Help", "Broken" }, result.Config.Links.Select(l => l.Name));
        Assert.False(result.Config.Security.AllowElevation);
        Assert.NotEmpty(FixRegistry.BuildFixes(result.Config.Fixes));
    }

    [Theory]
    [InlineData(true, true, false, "Company")]
    [InlineData(true, false, true, "Company")]
    [InlineData(true, true, true, "Mine")] // An administrator can try another file.
    [InlineData(false, false, false, "Mine")]
    public async Task CompanyFile_CannotBeReplacedByTheUser(bool isProtected, bool isExplicit, bool isAdministrator, string expected)
    {
        var mine = Write("""{ "branding": { "productName": "Mine" }, "fixes": [ { "id": "flush-dns", "visible": false } ] }""");
        var company = Write("""{ "branding": { "productName": "Company" } }""");
        var result = await new ConfigLoader(
            new[] { new ConfigCandidate(mine, false, isExplicit), new ConfigCandidate(company, true) },
            isProtected: path => path == company && isProtected,
            isAdministrator: isAdministrator).LoadAsync();

        Assert.Equal(expected, result.Config.Branding.ProductName);
        Assert.Empty(result.Config.Fixes);
    }

    [Fact]
    public async Task BrokenCompanyFile_DoesNotLetTheUsersFileIn()
    {
        var mine = Write("""{ "branding": { "productName": "Mine" } }""");
        var company = Write("{ ");
        var result = await new ConfigLoader(
            new[] { new ConfigCandidate(mine, false), new ConfigCandidate(company, true) },
            isProtected: path => path == company).LoadAsync();

        Assert.Equal("embedded-default", result.Source);
        Assert.Equal(company, Assert.Single(result.Problems).Source);
    }

    [Fact]
    public async Task Policy_WinsOverFilesTenantsAndTheUser()
    {
        SetPolicy("User",
            ("branding.productName", "User policy"), ("branding.supportEmail", "user@example.com"),
            ("Configuration", """{ "fixes": [ { "id": "flush-dns", "visible": false } ] }"""));
        SetPolicy("Computer",
            ("branding.productName", "Computer policy"), ("branding.theme", "dark"), ("featureFlags.showOtp", 0),
            ("passwordPolicy.onPremDays", 60), ("layout.preferredCorner", "topleft"),
            ("supportInfo.text", new[] { "Line 1", "Line 2" }),
            ("Configuration", new[] { "{", "\"links\": [ { \"name\": \"Policy\", \"url\": \"https://example.com\" } ]", "}" }));
        var file = Write("""
            {
              "branding": { "productName": "File", "companyName": "Contoso" },
              "links": [],
              "contacts": [ { "label": "Desk" } ],
              "tenantOverrides": {
                "8d6d9f0e-6f57-4b19-9d3f-2f6a5f3f7d10": {
                  "branding": { "productName": "Tenant", "logoHeight": 20 },
                  "featureFlags": { "showOtp": true },
                  "links": [ { "name": "Tenant", "url": "https://example.com" } ],
                  "supportInfo": { "title": "Tenant", "text": "Tenant" }
                }
              }
            }
            """);

        var result = await new ConfigLoader(new[] { new ConfigCandidate(file, true) }, ReadPolicy(), isProtected: _ => true).LoadAsync();
        var config = ConfigMerger.Merge(result.Config, "8D6D9F0E-6f57-4b19-9d3f-2f6a5f3f7d10");

        Assert.Equal("fixes", Assert.Single(result.Problems).Setting); // Only administrators' own policies may change actions.
        Assert.True(result.HasPolicy);
        Assert.Equal(("Computer policy", "user@example.com", "Contoso", 20),
            (config.Branding.ProductName, config.Branding.SupportEmail, config.Branding.CompanyName, config.Branding.LogoHeight));
        Assert.False(config.FeatureFlags.ShowOtp);
        Assert.Equal(60, config.PasswordPolicy.OnPremDays);
        Assert.Equal(PreferredCorner.TopLeft, config.Layout.PreferredCorner);
        Assert.Equal("Policy", Assert.Single(config.Links).Name);
        Assert.Equal(("Tenant", "Line 1\nLine 2"), (config.SupportInfo.Title, config.SupportInfo.Text));
        Assert.Single(config.Contacts);

        // An enforced theme also wins over the one the user picked earlier.
        var settings = UserSettings.Load(Path.Combine(_folder, "settings.json"));
        settings.Theme = "Light";
        using var model = new MainViewModel(config, file, settings, isProcessElevated: false);
        Assert.False(model.ShowThemePicker);
    }

    [Fact]
    public async Task PolicyMistakes_AreReported()
    {
        SetPolicy("Computer", ("branding.produktName", "X"), ("links", "[]"), ("featureFlags.showOtp", 5),
            ("layout.defaultWidth", "wide"), ("Configuration", "{ \"links\": "));
        var policy = ReadPolicy();
        var mine = Write("""{ "branding": { "productName": "Mine" } }""");
        var result = await new ConfigLoader(new[] { new ConfigCandidate(mine, false) }, policy).LoadAsync();

        Assert.Equal(new[] { "", "branding.produktName", "featureFlags.showOtp", "layout.defaultWidth", "links" },
            result.Problems.Select(p => p.Setting).Order(StringComparer.Ordinal));
        Assert.NotEqual("Mine", result.Config.Branding.ProductName);
    }

    [Fact]
    public async Task Check_ReportsAndSetsTheExitCode()
    {
        Assert.Equal(0, (await ConfigCheck.RunAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "config.example.json"))).ExitCode);
        Assert.Equal(1, (await ConfigCheck.RunAsync(Path.Combine(_folder, "missing.json"))).ExitCode);
        var (report, exitCode) = await ConfigCheck.RunAsync(Write("""{ "links": [ { "name": "A", "url": "a" } ] }"""));
        Assert.Equal(1, exitCode);
        Assert.Contains("links[0].url: must be a full address", report);
    }

    private string Write(string json)
    {
        var path = Path.Combine(_folder, $"{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        return path;
    }

    private void SetPolicy(string scope, params (string Name, object Value)[] values)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"{_key}\{scope}");
        foreach (var (name, value) in values)
        {
            key.SetValue(name, value);
        }
    }

    private ConfigPolicy ReadPolicy() => ConfigPolicy.Read(
        (Registry.CurrentUser, $@"{_key}\User", "User policy", false),
        (Registry.CurrentUser, $@"{_key}\Computer", "Computer policy", true));
}
