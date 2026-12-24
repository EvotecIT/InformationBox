using System;
using System.Globalization;
using InformationBox.UI.ViewModels;

namespace InformationBox.Services;

/// <summary>
/// Decides when the password reminder is due.
/// </summary>
internal static class PasswordReminder
{
    /// <summary>Formats a day for <c>UserSettings.LastPasswordReminder</c>.</summary>
    internal static string DayKey(DateTimeOffset now) =>
        now.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Returns whether to notify now: at most once per day, and only when reminders are on.</summary>
    internal static bool IsDue(PasswordStatusViewModel status, string? lastReminder, DateTimeOffset now) =>
        status.NotifyDays > 0 && status.NeedsAttention && lastReminder != DayKey(now);
}
