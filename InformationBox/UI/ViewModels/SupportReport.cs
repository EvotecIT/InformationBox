using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using InformationBox.Services;

namespace InformationBox.UI.ViewModels;

/// <summary>An action the user ran in this session.</summary>
/// <param name="At">When it finished.</param>
/// <param name="Name">Name of the action.</param>
/// <param name="Outcome">Result in plain words.</param>
internal sealed record FixRun(DateTimeOffset At, string Name, string Outcome);

/// <summary>
/// Writes the summary a user sends to IT. It holds only what the window already shows, never one-time password data.
/// </summary>
internal static class SupportReport
{
    // Windows and mail apps cut off or refuse longer links.
    private const int MaxMailLink = 2000;

    internal static string Build(
        string? description,
        IReadOnlyList<HealthIssue> issues,
        IReadOnlyList<FixRun> fixes,
        string passwordStatus,
        params IEnumerable<InfoRow>[] details)
    {
        var text = new StringBuilder();
        text.AppendLine(string.IsNullOrWhiteSpace(description) ? "Problem: (not described)" : $"Problem: {description.Trim()}");

        text.AppendLine().AppendLine("Found by Information Box:");
        text.AppendLine(issues.Count == 0 ? "- Nothing" : string.Join(Environment.NewLine, issues.Select(i => $"- {i.Title}")));

        text.AppendLine().AppendLine("Already tried:");
        text.AppendLine(fixes.Count == 0 ? "- Nothing" : string.Join(Environment.NewLine, fixes.Select(f =>
            $"- {f.At.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)} {f.Name}: {f.Outcome}")));

        text.AppendLine().AppendLine("Details:");
        text.AppendLine($"Password: {passwordStatus}");
        foreach (var row in details.SelectMany(rows => rows).DistinctBy(r => r.Label))
        {
            text.AppendLine($"{row.Label}: {row.Value}");
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>
    /// Returns the message body, and whether the full report has to travel on the clipboard because it is too long for a mail link.
    /// </summary>
    internal static (string Body, bool NeedsPaste) BuildMailBody(string address, string subject, string report) =>
        UrlLauncher.BuildMailLink(address, subject, report).Length <= MaxMailLink
            ? (report, false)
            : ("Press Ctrl+V here to paste the summary from Information Box.", true);
}
