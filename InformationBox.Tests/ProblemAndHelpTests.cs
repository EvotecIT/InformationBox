using InformationBox.Config;
using InformationBox.Config.Fixes;
using InformationBox.Services;
using InformationBox.UI.ViewModels;
using Xunit;

namespace InformationBox.Tests;

/// <summary>
/// Covers when a problem is raised, what is offered for it, and the summary sent to IT.
/// </summary>
public class ProblemAndHelpTests
{
    private const long Gigabyte = 1024L * 1024 * 1024;

    [Theory]
    [InlineData(4, 60, true)]
    [InlineData(20, 256, true)]
    [InlineData(30, 256, false)]
    [InlineData(300, 4000, false)] // 7% of a large disk is still plenty.
    public void LowDiskSpace_DependsOnWhatIsLeft(long free, long total, bool isProblem) =>
        Assert.Equal(isProblem, HealthCheckBuilder.BuildDiskRow(free * Gigabyte, total * Gigabyte).Issue is not null);

    [Theory]
    [InlineData("Offline", null, false, "not connected")]
    [InlineData("Wi-Fi", "169.254.10.2", true, "address")]
    [InlineData("Wi-Fi", "192.168.1.2", true, "no internet")]
    [InlineData("Wi-Fi", "192.168.1.2", false, null)]
    public void ConnectionProblem_NamesTheCause(string type, string? address, bool internetMissing, string? expected)
    {
        var issue = HealthCheckBuilder.FindConnectionIssue(new NetworkStatus(type, null, null, address, false), internetMissing);
        if (expected is null) Assert.Null(issue);
        else Assert.Contains(expected, issue!.Title);
    }

    [Fact]
    public void Restart_IsAskedForOnlyOnce()
    {
        Assert.NotNull(HealthCheckBuilder.BuildUptimeRow(TimeSpan.FromDays(20), restartPending: false).Issue);
        Assert.Null(HealthCheckBuilder.BuildUptimeRow(TimeSpan.FromDays(20), restartPending: true).Issue);
        Assert.Null(HealthCheckBuilder.BuildUptimeRow(TimeSpan.FromDays(3), restartPending: false).Issue);
    }

    [Fact]
    public void IntuneSync_IsAProblemOnlyWhenKnownToBeOld()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.NotNull(HealthCheckBuilder.BuildIntuneSyncRow(now.AddDays(-20), now).Issue);
        Assert.Null(HealthCheckBuilder.BuildIntuneSyncRow(now.AddDays(-2), now).Issue);
        Assert.Null(HealthCheckBuilder.BuildIntuneSyncRow(null, now).Issue);
    }

    [Fact]
    public void EveryProblem_OffersExistingActionsAndAllowedSettings()
    {
        var offline = new NetworkStatus("Offline", null, null, null, false);
        var issues = new[]
        {
            HealthCheckBuilder.BuildDiskRow(0, Gigabyte).Issue,
            HealthCheckBuilder.FindConnectionIssue(offline, false),
            HealthCheckBuilder.FindConnectionIssue(offline with { ConnectionType = "Wi-Fi", Ipv4Address = "169.254.1.1" }, false),
            HealthCheckBuilder.FindConnectionIssue(offline with { ConnectionType = "Wi-Fi" }, true),
            HealthCheckBuilder.BuildOneDriveRow().Issue,
            HealthCheckBuilder.BuildIntuneSyncRow(DateTimeOffset.UnixEpoch, DateTimeOffset.UtcNow).Issue
        };
        var fixes = FixRegistry.BuildFixes(Array.Empty<FixAction>()).Select(f => f.Id).ToHashSet();

        Assert.All(issues, issue =>
        {
            Assert.True(issue!.FixId is not null || issue.HasSettings);
            if (issue.FixId is not null) Assert.Contains(issue.FixId, fixes);
            if (issue.HasSettings) Assert.True(UrlLauncher.IsAllowedDestination(issue.SettingsUrl));
        });
    }

    [Fact]
    public async Task Problems_AreShownWithTheirFix_UnlessItIsHiddenOrBlocked()
    {
        var rows = new[]
        {
            new InfoRow("Fine", "OK"),
            new InfoRow("Disk", "Low", new HealthIssue("full", "Full", "Clean", "clear-temp-files")),
            new InfoRow("Scan", "Bad", new HealthIssue("broken", "Broken", "Scan", "sfc-scan"))
        };

        using var vm = CreateViewModel(new AppConfig { Health = NoPings });
        await vm.HealthCheck;
        vm.ApplyIssues(rows, completed: true);
        Assert.Equal(new[] { "clear-temp-files", null }, vm.Issues.Select(i => i.Fix?.Id));
        Assert.False(vm.ShowNoIssues);

        vm.ApplyIssues(rows[..1], completed: false);
        Assert.False(vm.ShowNoIssues);
        vm.ApplyIssues(rows[..1], completed: true);
        Assert.True(vm.ShowNoIssues);

        using var hidden = CreateViewModel(new AppConfig
        {
            Health = NoPings,
            Fixes = new[] { new FixAction { Id = "clear-temp-files", Visible = false } }
        });
        await hidden.HealthCheck;
        hidden.ApplyIssues(rows, completed: true);
        Assert.All(hidden.Issues, i => Assert.False(i.HasFix));

        using var off = CreateViewModel(new AppConfig { Health = NoPings, FeatureFlags = new FeatureFlags { ShowHealth = false } });
        await off.HealthCheck;
        off.ApplyIssues(rows, completed: true);
        Assert.False(off.HasIssues);
        Assert.False(off.ShowNoIssues);
    }

    [Fact]
    public void Report_ContainsTheProblemWhatWasFoundAndWhatWasTried()
    {
        var report = SupportReport.Build(
            " Outlook won't open ",
            new[] { new HealthIssue("disk", "Disk is full.", "Clean") },
            new[] { new FixRun(DateTimeOffset.Now, "Restart Outlook", "failed (still open)") },
            "9 days",
            new[] { new InfoRow("Connection", "Wi-Fi") },
            new[] { new InfoRow("Connection", "Wi-Fi"), new InfoRow("Uptime", "2d") });

        Assert.StartsWith("Problem: Outlook won't open", report);
        Assert.Contains("- Disk is full.", report);
        Assert.Contains("Restart Outlook: failed (still open)", report);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(report, "Connection:"));
        Assert.EndsWith("Uptime: 2d", report);
    }

    [Fact]
    public void MailLink_KeepsTextOutOfTheMailFields_AndLongReportsArePasted()
    {
        var link = UrlLauncher.BuildMailLink("it@example.com?bcc=x@example.com", "A&B", "one\ntwo&cc=y@example.com");
        Assert.Equal("mailto:it@example.com%3Fbcc%3Dx@example.com?subject=A%26B&body=one%0D%0Atwo%26cc%3Dy%40example.com", link);

        Assert.Equal(("short", false), SupportReport.BuildMailBody("it@example.com", "Help", "short"));
        var (body, needsPaste) = SupportReport.BuildMailBody("it@example.com", "Help", new string('x', 3000));
        Assert.True(needsPaste);
        Assert.Contains("Ctrl+V", body);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("not an address", null)]
    [InlineData("it@example.com", "it@example.com")]
    [InlineData("IT Support <it@example.com>", "it@example.com")]
    public void Email_IsOfferedOnlyWithAUsableAddress(string configured, string? address)
    {
        using var vm = CreateViewModel(new AppConfig { Health = NoPings, Branding = new Branding { SupportEmail = configured } });
        Assert.Equal(address, vm.HelpAddress);
        Assert.Equal(address is not null, vm.CanEmailHelp);
    }

    [Fact]
    public void Problem_IsNotifiedOnce_AfterItHasLasted()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ibx_{Guid.NewGuid():N}.json");
        try
        {
            var disk = new HealthIssue("disk", "Almost full: 4 GB left.", "Clean");
            var start = DateTimeOffset.UtcNow;
            var notifier = new ProblemNotifier(UserSettings.Load(path));

            Assert.Null(notifier.Check(new[] { disk }, isSeen: false, start));
            Assert.True(notifier.IsWaiting);
            Assert.Contains("4 GB", notifier.Check(new[] { disk }, false, start.AddMinutes(11)));
            Assert.False(notifier.IsWaiting);

            // The text changes, the problem doesn't. A restart of the app doesn't repeat it either.
            var same = disk with { Title = "Almost full: 3 GB left." };
            Assert.Null(notifier.Check(new[] { same }, false, start.AddDays(3)));
            notifier = new ProblemNotifier(UserSettings.Load(path));
            Assert.Null(notifier.Check(new[] { same }, false, start.AddDays(4)));
            Assert.False(notifier.IsWaiting);

            // Solved, and back a week later: that is a new problem.
            Assert.Null(notifier.Check(Array.Empty<HealthIssue>(), false, start.AddDays(5)));
            Assert.Null(notifier.Check(new[] { same }, false, start.AddDays(12)));
            Assert.NotNull(notifier.Check(new[] { same }, false, start.AddDays(12).AddMinutes(11)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Notifications_StayQuiet_ForShortSeenAndRepeatedProblems()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ibx_{Guid.NewGuid():N}.json");
        try
        {
            var start = DateTimeOffset.UtcNow;
            var none = Array.Empty<HealthIssue>();
            var notifier = new ProblemNotifier(UserSettings.Load(path));

            // Gone before the delay ended; the delay starts again next time.
            var brief = new[] { new HealthIssue("brief", "Brief", "Wait") };
            Assert.Null(notifier.Check(brief, false, start));
            Assert.Null(notifier.Check(none, false, start.AddMinutes(5)));
            Assert.Null(notifier.Check(brief, false, start.AddMinutes(12)));
            Assert.NotNull(notifier.Check(brief, false, start.AddMinutes(23)));

            // Comes and goes on the same day.
            Assert.Null(notifier.Check(none, false, start.AddHours(1)));
            Assert.Null(notifier.Check(brief, false, start.AddHours(2)));
            Assert.Null(notifier.Check(brief, false, start.AddHours(3)));

            // Already read in the window.
            var seen = new[] { new HealthIssue("seen", "Seen", "Read") };
            Assert.Null(notifier.Check(seen, isSeen: true, start.AddHours(4)));
            Assert.Null(notifier.Check(seen, false, start.AddHours(5)));

            var offline = HealthCheckBuilder.FindConnectionIssue(new NetworkStatus("Offline", null, null, null, false), false)!;
            Assert.Null(notifier.Check(new[] { offline }, false, start.AddHours(6)));
            Assert.False(notifier.IsWaiting);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SeveralProblems_ShareOneMessage_ThatWindowsAccepts()
    {
        var issues = Enumerable.Range(1, 9).Select(i => new HealthIssue($"p{i}", new string('x', 90), "Act")).ToArray();
        var path = Path.Combine(Path.GetTempPath(), $"ibx_{Guid.NewGuid():N}.json");
        try
        {
            var notifier = new ProblemNotifier(UserSettings.Load(path));
            notifier.Check(issues, false, DateTimeOffset.UtcNow);
            var message = notifier.Check(issues, false, DateTimeOffset.UtcNow.AddMinutes(11));
            Assert.StartsWith("9 problems found", message);
            Assert.InRange(message!.Length, 1, 255);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static HealthOptions NoPings => new() { PingTargets = Array.Empty<HealthEndpoint>() };

    private static MainViewModel CreateViewModel(AppConfig config)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ibx_{Guid.NewGuid():N}.json");
        config = config with { FeatureFlags = config.FeatureFlags with { ShowOtp = false } };
        return new MainViewModel(config, "test", UserSettings.Load(path), false);
    }
}
