using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Threading.Tasks;
using System.Windows.Input;
using InformationBox.Config.Fixes;
using InformationBox.Services;
using InformationBox.UI.Commands;

namespace InformationBox.UI.ViewModels;

/// <summary>
/// Problems found on this computer, and asking IT for help.
/// </summary>
public sealed partial class MainViewModel
{
    private readonly List<FixRun> _fixHistory = new();
    private bool _healthChecked;
    private bool _isStatusSelected = true;
    private bool _isTroubleshootSelected;
    private bool _isSupportSelected;
    private bool _showHelpDetails;
    private string _helpDescription = string.Empty;
    private string _helpStatus = string.Empty;

    /// <summary>
    /// Gets the problems found by the last completed health check.
    /// </summary>
    public IReadOnlyList<HealthIssueRow> Issues { get; private set; } = Array.Empty<HealthIssueRow>();

    /// <summary>
    /// Gets whether any problem was found.
    /// </summary>
    public bool HasIssues => Issues.Count > 0;

    /// <summary>
    /// Gets whether to say that everything is fine. Stays off until the checks have finished.
    /// </summary>
    public bool ShowNoIssues =>
        ShowHealthTab && _healthChecked && !HasIssues && !PasswordStatus.NeedsAttention && !ShowPasswordUnavailable;

    /// <summary>
    /// Runs the action offered for a problem.
    /// </summary>
    public ICommand FixIssueCommand { get; }

    /// <summary>
    /// Opens the form for asking IT for help.
    /// </summary>
    public ICommand GetHelpCommand { get; }

    /// <summary>
    /// Opens an email to IT with the summary.
    /// </summary>
    public ICommand EmailHelpCommand { get; }

    /// <summary>
    /// Copies the summary.
    /// </summary>
    public ICommand CopyHelpCommand { get; }

    /// <summary>
    /// Gets or sets whether the Status tab is open.
    /// </summary>
    public bool IsStatusSelected
    {
        get => _isStatusSelected;
        set
        {
            _isStatusSelected = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Gets or sets whether the Troubleshoot tab is open.
    /// </summary>
    public bool IsTroubleshootSelected
    {
        get => _isTroubleshootSelected;
        set
        {
            _isTroubleshootSelected = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Gets or sets whether the Support tab is open.
    /// </summary>
    public bool IsSupportSelected
    {
        get => _isSupportSelected;
        set
        {
            _isSupportSelected = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Gets or sets the user's own description of the problem.
    /// </summary>
    public string HelpDescription
    {
        get => _helpDescription;
        set
        {
            _helpDescription = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HelpReport));
        }
    }

    /// <summary>
    /// Gets or sets whether the complete summary is shown before it is sent.
    /// </summary>
    public bool ShowHelpDetails
    {
        get => _showHelpDetails;
        set
        {
            _showHelpDetails = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HelpReport));
        }
    }

    /// <summary>
    /// Gets what happened after the summary was copied or an email was opened.
    /// </summary>
    public string HelpStatus
    {
        get => _helpStatus;
        private set
        {
            _helpStatus = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasHelpStatus));
        }
    }

    /// <summary>
    /// Gets whether there is a result to show.
    /// </summary>
    public bool HasHelpStatus => _helpStatus.Length > 0;

    /// <summary>
    /// Gets whether a usable support address is configured.
    /// </summary>
    public bool CanEmailHelp => HelpAddress is not null;

    // The setting may include a display name, which a mail link can't carry.
    internal string? HelpAddress =>
        MailAddress.TryCreate(Config.Branding.SupportEmail, out var address) ? address.Address : null;

    /// <summary>
    /// Gets the summary exactly as it is copied or sent.
    /// </summary>
    public string HelpReport => SupportReport.Build(
        HelpDescription,
        Issues.Select(i => i.Issue).ToList(),
        _fixHistory,
        $"{PasswordStatus.DaysLeftText} ({PasswordStatus.StatusText})",
        new InfoRow[]
        {
            new("Computer", Environment.MachineName),
            new("User", PrimaryUpn),
            new("Windows", Environment.OSVersion.Version.ToString()),
            new("App version", AppVersion)
        },
        _customRows,
        NetworkRows,
        _healthRowsCache ?? HealthRows);

    /// <summary>
    /// Updates the health checks when the window opens, so an old problem isn't shown as current.
    /// </summary>
    /// <param name="force">Whether to check again even when the last result is recent.</param>
    internal void RefreshHealth(bool force = false) => ScheduleHealthRefresh(force);

    /// <summary>Raised on the UI thread after a health check finished.</summary>
    internal event EventHandler? IssuesChecked;

    /// <summary>Gets the running or last health check.</summary>
    internal Task HealthCheck => _healthRefreshTask ?? Task.CompletedTask;

    internal void ApplyIssues(IReadOnlyList<InfoRow> rows, bool completed)
    {
        Issues = !ShowHealthTab
            ? Array.Empty<HealthIssueRow>()
            : rows.Where(r => r.Issue is not null)
                .Select(r => new HealthIssueRow(r.Issue!, FindRunnableFix(r.Issue!.FixId)))
                .ToList();
        _healthChecked = completed;
        OnPropertyChanged(nameof(Issues));
        OnPropertyChanged(nameof(HasIssues));
        OnPropertyChanged(nameof(ShowNoIssues));
        OnPropertyChanged(nameof(HelpReport));
        if (completed)
        {
            IssuesChecked?.Invoke(this, EventArgs.Empty);
        }
    }

    // An action IT has hidden, or that needs rights the user lacks, is not offered.
    private FixAction? FindRunnableFix(string? id) =>
        id is null ? null : Fixes.FirstOrDefault(f => f.Id == id && !IsBlockedByElevation(f));

    private void FixIssue(HealthIssueRow? row)
    {
        if (row?.Fix is not { } fix)
        {
            return;
        }

        IsTroubleshootSelected = true;
        if (!IsFixIdle)
        {
            // Another action is running. Its output is what the tab shows now.
            return;
        }

        FixSearchText = string.Empty;
        SelectedFix = fix;
        SafeFireAndForget(RunSelectedFixAsync());
    }

    private void OpenHelp()
    {
        HelpStatus = string.Empty;
        IsSupportSelected = true;
    }

    private void RecordFix(string name, string outcome)
    {
        _fixHistory.Add(new FixRun(DateTimeOffset.UtcNow, name, outcome));
        OnPropertyChanged(nameof(HelpReport));
    }

    private static string DescribeOutcome(CommandResult result, bool cancelled)
    {
        if (cancelled) return "cancelled";
        if (result.Success) return "completed";
        var error = result.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return string.IsNullOrEmpty(error) ? "failed" : $"failed ({(error.Length > 160 ? error[..160] + "..." : error)})";
    }

    private void EmailHelp()
    {
        if (HelpAddress is not { } address)
        {
            return;
        }

        var subject = $"Help needed: {Environment.MachineName}";
        var report = HelpReport;
        var (body, needsPaste) = SupportReport.BuildMailBody(address, subject, report);
        if (needsPaste && !TryCopy(report))
        {
            HelpStatus = "The summary couldn't be copied. Try again.";
            return;
        }

        HelpStatus = !UrlLauncher.OpenMail(address, subject, body)
            ? $"No mail app could be opened. Copy the summary and send it to {address}."
            : needsPaste
                ? "The summary is on the clipboard. Press Ctrl+V in the email, check it and send it."
                : "Check the email and send it. Nothing is sent until you do.";
    }

    private void CopyHelp() => HelpStatus = TryCopy(HelpReport)
        ? "Copied. Paste it into a ticket, chat or email."
        : "The summary couldn't be copied. Try again.";
}
