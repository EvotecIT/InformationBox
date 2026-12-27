namespace InformationBox.UI.ViewModels;

/// <summary>
/// Simple label/value pair for overview display.
/// </summary>
/// <param name="Label">Column label.</param>
/// <param name="Value">Associated value text.</param>
/// <param name="Issue">What the user can do about this value, or <c>null</c> when it needs no action.</param>
/// <param name="IsGood">Whether a check confirmed that this is as it should be.</param>
public sealed record InfoRow(string Label, string? Value, HealthIssue? Issue = null, bool IsGood = false)
{
    /// <summary>Gets whether this needs the user's attention.</summary>
    public bool IsProblem => Issue is not null;
}
