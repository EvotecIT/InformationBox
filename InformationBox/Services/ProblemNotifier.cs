using System;
using System.Collections.Generic;
using System.Linq;
using InformationBox.Config;
using InformationBox.UI.ViewModels;

namespace InformationBox.Services;

/// <summary>
/// Decides which problems deserve a notification: each one once, and only when it lasts and the user hasn't seen it.
/// </summary>
internal sealed class ProblemNotifier
{
    /// <summary>How long a problem must last. Apps and networks need a moment after sign-in or a change.</summary>
    internal static readonly TimeSpan Delay = TimeSpan.FromMinutes(10);

    // A problem that comes and goes is not repeated within this time.
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromDays(1);

    // Windows limits the text of a tray notification.
    private const int MaxLength = 255;

    private readonly UserSettings _settings;
    private readonly Dictionary<string, DateTimeOffset> _firstSeen = new();

    internal ProblemNotifier(UserSettings settings) => _settings = settings;

    /// <summary>Gets whether a new problem should be checked again after <see cref="Delay"/>.</summary>
    internal bool IsWaiting => _firstSeen.Count > 0;

    /// <summary>
    /// Processes a completed health check and returns the message to show, or <c>null</c>.
    /// </summary>
    /// <param name="issues">Problems found by the check.</param>
    /// <param name="isSeen">Whether the user is looking at the window.</param>
    /// <param name="now">Current time.</param>
    internal string? Check(IReadOnlyCollection<HealthIssue> issues, bool isSeen, DateTimeOffset now)
    {
        var known = _settings.NotifiedProblems;
        var current = issues.Where(i => i.Notify).DistinctBy(i => i.Id).ToList();
        var ids = current.Select(i => i.Id).ToHashSet();

        var solved = known.Where(k => !ids.Contains(k.Key) && now - k.Value >= QuietPeriod).Select(k => k.Key).ToList();
        solved.ForEach(id => known.Remove(id));
        foreach (var id in _firstSeen.Keys.Where(id => !ids.Contains(id)).ToList())
        {
            _firstSeen.Remove(id);
        }

        var done = new List<HealthIssue>();
        foreach (var issue in current.Where(i => !known.ContainsKey(i.Id)))
        {
            _firstSeen.TryAdd(issue.Id, now);
            if (isSeen || now - _firstSeen[issue.Id] >= Delay)
            {
                _firstSeen.Remove(issue.Id);
                known[issue.Id] = now;
                done.Add(issue);
            }
        }

        if (solved.Count > 0 || done.Count > 0)
        {
            _settings.Save();
        }

        return isSeen || done.Count == 0 ? null : Describe(done);
    }

    private static string Describe(List<HealthIssue> issues)
    {
        var text = issues.Count == 1
            ? $"{issues[0].Title}\nSelect this message to see what to do."
            : $"{issues.Count} problems found. Select this message to see what to do.\n{string.Join("\n", issues.Select(i => i.Title))}";
        return text.Length <= MaxLength ? text : text[..(MaxLength - 3)] + "...";
    }
}
