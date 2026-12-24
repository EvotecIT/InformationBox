using System.Net.NetworkInformation;
using System.Xml.Linq;
using InformationBox.Config;
using InformationBox.Services;
using InformationBox.UI.ViewModels;
using Xunit;

namespace InformationBox.Tests;

/// <summary>
/// Covers what the app tells users about their password, network and device.
/// </summary>
public class StatusAccuracyTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 10, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Directory_UsesTheExpiryDateFromTheDomain_NotTheConfiguredDays()
    {
        var changed = Now.AddDays(-10);
        var result = PasswordAgeResult.FromDirectory(
            changed.ToFileTime(), 0x200, Now.AddDays(32).ToFileTime(), policyDays: 360, Now);

        Assert.Equal(32, result.DaysLeft);
        Assert.False(result.IsEstimated);
    }

    [Theory]
    [InlineData(0x200, long.MaxValue)]
    [InlineData(0x10200, 0L)]
    public void Directory_RecognizesPasswordsWithoutExpiry(int accountControl, long expiry)
    {
        var result = PasswordAgeResult.FromDirectory(Now.ToFileTime(), accountControl, expiry, 90, Now);
        Assert.True(result.NeverExpires);
        Assert.Null(result.DaysLeft);
    }

    [Fact]
    public void Directory_ZeroLastSet_MeansChangeAtNextSignIn()
    {
        var result = PasswordAgeResult.FromDirectory(0, 0x200, 0, 90, Now);
        Assert.True(result.MustChange);
        Assert.False(result.NeverExpires);
        Assert.Equal("Change now", View(result).DaysLeftText);
    }

    [Fact]
    public void PasswordThatExpiredEarlierToday_IsExpired()
    {
        var view = View(PasswordAgeResult.FromExpiry(null, null, Now.AddHours(-1), false, Now));
        Assert.True(view.DaysLeft < 0);
        Assert.Equal("Expired", view.DaysLeftText);
        Assert.Equal("Your password has expired.", view.AttentionText);
    }

    [Fact]
    public void EstimatedDates_AreLabelled_AndMonthNamesStayEnglish()
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new("pl-PL");
            var view = View(PasswordAgeResult.Estimate(Now.AddDays(-80), 90, Now));
            Assert.Equal("Expires 20 Jun (estimated)", view.StatusText);
            Assert.Equal("Your password should expire in 10 days.", view.AttentionText);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public async Task SyncedAccount_IgnoresTheCloudNeverExpiresFlag()
    {
        var user = new GraphUser
        {
            OnPremisesSyncEnabled = true,
            PasswordPolicies = "DisablePasswordExpiration",
            LastPasswordChangeDateTime = DateTimeOffset.UtcNow.AddDays(-10)
        };
        var policy = new PasswordPolicy { OnPremDays = 90, CloudDays = 0 };
        var directory = PasswordAgeResult.FromExpiry(null, null, DateTimeOffset.UtcNow.AddDays(20), false, DateTimeOffset.UtcNow);

        var onNetwork = await new GraphPasswordAgeProvider(new Graph(user), (_, _) => Task.FromResult<PasswordAgeResult?>(directory))
            .GetAsync(policy, TenantContext.Unknown);
        var remote = await new GraphPasswordAgeProvider(new Graph(user), (_, _) => throw new InvalidOperationException("no DC"))
            .GetAsync(policy, TenantContext.Unknown);

        Assert.Equal(20, onNetwork.DaysLeft);
        Assert.False(remote.NeverExpires);
        Assert.True(remote.IsEstimated);
        Assert.Equal(80, remote.DaysLeft);
    }

    [Fact]
    public void Estimate_DoesNotReplaceAnExactDateForTheSamePassword()
    {
        var exact = PasswordAgeResult.FromExpiry(Now.AddDays(-10), null, Now.AddDays(5), false, Now);
        Assert.Same(exact, PasswordAgeResult.PreferExact(exact, PasswordAgeResult.Estimate(Now.AddDays(-10).AddMinutes(3), 90, Now)));

        var changedSince = PasswordAgeResult.Estimate(Now.AddDays(-1), 90, Now);
        Assert.Same(changedSince, PasswordAgeResult.PreferExact(exact, changedSince));

        // "No expiry" from the configured number of days is a fallback too.
        var configured = PasswordAgeResult.Estimate(Now.AddDays(-10), 0, Now);
        Assert.True(configured.NeverExpires);
        Assert.Same(exact, PasswordAgeResult.PreferExact(exact, configured));
    }

    [Theory]
    [InlineData(14, 14, null, true)]
    [InlineData(15, 14, null, false)]
    [InlineData(3, 14, "2026-06-10", false)]
    [InlineData(3, 14, "2026-06-09", true)]
    [InlineData(-2, 0, null, false)]
    public void Reminder_AppearsOncePerDayInsideTheWindow(int daysLeft, int notifyDays, string? last, bool due)
    {
        var noon = new DateTimeOffset(new DateTime(2026, 6, 10, 12, 0, 0, DateTimeKind.Local));
        var view = new PasswordStatusViewModel(
            PasswordAgeResult.FromExpiry(null, null, noon.AddDays(daysLeft), false, noon), notifyDays, noon);
        Assert.Equal(due, PasswordReminder.IsDue(view, last, noon));
    }

    [Theory]
    [InlineData(NetworkInterfaceType.Ppp, "Corp VPN", true)]
    [InlineData(NetworkInterfaceType.Ethernet, "PANGP Virtual Ethernet Adapter Secure", true)]
    [InlineData((NetworkInterfaceType)53, "WireGuard Tunnel", true)]
    [InlineData(NetworkInterfaceType.Tunnel, "Microsoft Teredo Tunneling Adapter", false)]
    [InlineData(NetworkInterfaceType.Ethernet, "Intel(R) Ethernet Connection", false)]
    [InlineData(NetworkInterfaceType.Ethernet, "Hyper-V Virtual Ethernet Adapter", false)]
    [InlineData(NetworkInterfaceType.Ppp, "WAN Miniport (IP)", false)]
    public void VpnClients_AreRecognized(NetworkInterfaceType type, string description, bool expected) =>
        Assert.Equal(expected, NetworkInfoProvider.IsVpnAdapter(type, description));

    [Fact]
    public void IntuneSyncTime_IsReadAsUtc()
    {
        Assert.Equal(new DateTimeOffset(2026, 6, 10, 9, 5, 7, TimeSpan.Zero), HealthCheckBuilder.ParseSyncTime("20260610T090507Z"));
        Assert.Null(HealthCheckBuilder.ParseSyncTime("not a date"));
        Assert.Null(HealthCheckBuilder.ParseSyncTime(null));
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    [InlineData("Classic")]
    [InlineData("Ocean")]
    [InlineData("Forest")]
    [InlineData("Sunset")]
    public void ThemeText_MeetsMinimumContrast(string theme)
    {
        using var stream = OpenTheme(theme);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var colors = XDocument.Load(stream).Root!.Elements()
            .Where(e => e.Name.LocalName == "SolidColorBrush")
            .ToDictionary(e => e.Attribute(x + "Key")!.Value,
                e => (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(e.Attribute("Color")!.Value));

        foreach (var (text, background) in ContrastPairs)
        {
            var a = ThemeManager.GetLuminance(colors[text + "Brush"]) + 0.05;
            var b = ThemeManager.GetLuminance(colors[background + "Brush"]) + 0.05;
            var ratio = Math.Max(a, b) / Math.Min(a, b);
            Assert.True(ratio >= 4.5, $"{theme}: {text} on {background} is {ratio:F2}:1");
        }
    }

    private static readonly (string Text, string Background)[] ContrastPairs =
    {
        ("TextPrimary", "WindowBackground"), ("TextPrimary", "CardBackground"), ("TextPrimary", "ChipHoverBackground"),
        ("TextSecondary", "WindowBackground"), ("TextSecondary", "CardBackground"),
        ("TextMuted", "WindowBackground"), ("TextMuted", "CardBackground"), ("TextMuted", "ChipHoverBackground"),
        ("TextLabel", "CardBackground"), ("TextLabel", "ChipBackground"),
        ("StatusCardLabel", "StatusCardBackground"), ("StatusCardValue", "StatusCardBackground"), ("StatusCardCaption", "StatusCardBackground"),
        ("TabInactiveForeground", "WindowBackground"), ("TabHoverForeground", "TabHoverBackground"),
        ("ChipForeground", "ChipBackground"), ("ChipForeground", "ChipHoverBackground"),
        ("CloseButtonForeground", "CloseButtonBackground"), ("CloseButtonForeground", "CloseButtonHoverBackground"),
        ("ComboBoxForeground", "ComboBoxBackground"), ("ComboBoxForeground", "ComboBoxItemHover"),
        ("WarningForeground", "WarningBackground"), ("SuccessForeground", "SuccessBackground"),
        ("OutputForeground", "OutputBackground"), ("AccentForeground", "Accent")
    };

    private static Stream OpenTheme(string theme)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            var path = Path.Combine(folder.FullName, "InformationBox", "Themes", theme + ".xaml");
            if (File.Exists(path)) return File.OpenRead(path);
        }

        throw new FileNotFoundException(theme);
    }

    private static PasswordStatusViewModel View(PasswordAgeResult result) => new(result, 14, Now);

    private sealed class Graph(GraphUser user) : IGraphClient
    {
        public Task<GraphUser?> GetMeAsync(CancellationToken cancellationToken = default) => Task.FromResult<GraphUser?>(user);
    }
}
