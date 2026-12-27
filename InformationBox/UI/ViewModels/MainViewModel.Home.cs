using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace InformationBox.UI.ViewModels;

/// <summary>
/// The Home tab: what needs attention, and a one-line summary of every section that can be opened.
/// </summary>
public sealed partial class MainViewModel
{
    private static readonly TimeSpan NoticeDuration = TimeSpan.FromSeconds(3);

    private bool _healthChecked;
    private bool _healthFinished;
    private string _notice = string.Empty;
    private int _noticeNumber;

    /// <summary>
    /// Gets whether health checks and the problems they find are shown.
    /// </summary>
    public bool ShowHealth => Config.FeatureFlags.ShowHealth;

    /// <summary>
    /// Gets everything the user should do something about, the password included.
    /// </summary>
    public IReadOnlyList<HealthIssueRow> AttentionRows { get; private set; } = Array.Empty<HealthIssueRow>();

    /// <summary>
    /// Gets whether anything needs attention.
    /// </summary>
    public bool HasAttention => AttentionRows.Count > 0;

    /// <summary>
    /// Gets the heading above <see cref="AttentionRows"/>.
    /// </summary>
    public string AttentionTitle => AttentionRows.Count == 1 ? "1 thing needs your attention" : $"{AttentionRows.Count} things need your attention";

    /// <summary>
    /// Gets whether to say that everything is fine. Stays off until the checks have finished.
    /// </summary>
    public bool ShowNoIssues => ShowHealth && _healthChecked && !HasAttention;

    /// <summary>
    /// Gets whether the first checks are still running and nothing was found yet.
    /// </summary>
    public bool ShowChecking => ShowHealth && !_healthFinished && !HasAttention;

    /// <summary>
    /// Gets the line below the connection type.
    /// </summary>
    public string NetworkCaption =>
        (NetworkStatus.ConnectionType == "Wi-Fi" ? NetworkStatus.Ssid : null) ?? NetworkStatus.AdapterName ?? "No adapter";

    /// <summary>
    /// Gets the state of the VPN in words.
    /// </summary>
    public string VpnCaption => NetworkStatus.IsVpn ? "VPN connected" : "No VPN";

    /// <summary>
    /// Gets the summary of the health checks.
    /// </summary>
    public string HealthSummary
    {
        get
        {
            var problems = HealthRows.Count(row => row.IsProblem);
            return HealthRows.Any(row => row.Value == HealthCheckBuilder.Checking) ? HealthCheckBuilder.Checking
                : problems > 0 ? $"{problems} of {HealthRows.Count} checks {(problems == 1 ? "needs" : "need")} attention"
                : _healthFinished && !_healthChecked ? "The checks couldn't be completed"
                : $"{HealthRows.Count} checks, no problems";
        }
    }

    /// <summary>
    /// Gets the summary of the network details.
    /// </summary>
    public string NetworkSummary => $"{NetworkStatus.ConnectionType} · {VpnCaption}";

    /// <summary>
    /// Gets the summary of the device and application details.
    /// </summary>
    public string DeviceSummary => $"{InfoCard.JoinTypeLabel}, version {AppVersion}";

    /// <summary>
    /// Gets the line in the header: a short confirmation, or when the data was last updated.
    /// </summary>
    public string StatusLine => _notice.Length > 0 ? _notice : LastUpdatedText;

    private void UpdateAttention()
    {
        var rows = new List<HealthIssueRow>();
        if (PasswordStatus.NeedsAttention)
        {
            rows.Add(new HealthIssueRow(new HealthIssue(
                "password",
                PasswordStatus.AttentionText,
                "Press Ctrl+Alt+Delete and select Change a password.",
                SettingsText: "Change password",
                SettingsUrl: HasPasswordChangeUrl ? Config.PasswordPolicy.ChangeUrl : null), null));
        }

        rows.AddRange(Issues);
        if (ShowPasswordUnavailable)
        {
            rows.Add(new HealthIssueRow(new HealthIssue(
                "password-unknown",
                "Your password status couldn't be checked.",
                "Connect to the company network or VPN, then select Refresh."), null));
        }

        AttentionRows = rows;
        OnPropertyChanged(nameof(ShowPasswordUnavailable));
        OnPropertyChanged(nameof(AttentionRows));
        OnPropertyChanged(nameof(AttentionTitle));
        OnPropertyChanged(nameof(HasAttention));
        OnPropertyChanged(nameof(ShowNoIssues));
        OnPropertyChanged(nameof(ShowChecking));
        OnPropertyChanged(nameof(HealthSummary));
    }

    private async Task ShowNoticeAsync(string text)
    {
        var number = ++_noticeNumber;
        _notice = text;
        OnPropertyChanged(nameof(StatusLine));
        await Task.Delay(NoticeDuration);
        if (number == _noticeNumber)
        {
            _notice = string.Empty;
            OnPropertyChanged(nameof(StatusLine));
        }
    }
}
