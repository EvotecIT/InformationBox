using InformationBox.Config.Fixes;

namespace InformationBox.UI.ViewModels;

/// <summary>
/// A problem found by a health check, with the way out of it.
/// </summary>
/// <param name="Id">Stable name of the problem, the same however its text changes.</param>
/// <param name="Title">What is wrong, in one sentence.</param>
/// <param name="Advice">What the user should do.</param>
/// <param name="FixId">Built-in action that helps, if any.</param>
/// <param name="SettingsText">Caption for opening <paramref name="SettingsUrl"/>.</param>
/// <param name="SettingsUrl">Windows Settings page that helps, if any.</param>
/// <param name="Notify">Whether the problem is worth a notification while the window is closed.</param>
public sealed record HealthIssue(
    string Id,
    string Title,
    string Advice,
    string? FixId = null,
    string? SettingsText = null,
    string? SettingsUrl = null,
    bool Notify = true)
{
    /// <summary>Gets whether a Settings page is offered.</summary>
    public bool HasSettings => SettingsUrl is not null;
}

/// <summary>
/// A problem as shown to this user, with the action only when they can run it.
/// </summary>
/// <param name="Issue">The problem.</param>
/// <param name="Fix">Action the user can run, or <c>null</c>.</param>
public sealed record HealthIssueRow(HealthIssue Issue, FixAction? Fix)
{
    /// <summary>Gets whether an action is offered.</summary>
    public bool HasFix => Fix is not null;

    /// <summary>Gets whether any button is offered.</summary>
    public bool HasActions => HasFix || Issue.HasSettings;
}
