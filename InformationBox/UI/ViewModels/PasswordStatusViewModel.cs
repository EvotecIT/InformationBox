using System;
using System.Globalization;
using InformationBox.Services;

namespace InformationBox.UI.ViewModels;

/// <summary>
/// Presents password expiry to the user.
/// </summary>
/// <param name="Result">Lookup result being shown.</param>
/// <param name="NotifyDays">Number of days before expiry at which the user is warned; zero turns warnings off.</param>
/// <param name="Now">Time the status was calculated at.</param>
public sealed record PasswordStatusViewModel(PasswordAgeResult Result, int NotifyDays, DateTimeOffset Now)
{
    /// <summary>Gets the days left until expiry; negative when expired.</summary>
    public int? DaysLeft => Result.NeverExpires || Result.MustChange ? null
        : Result.ExpiresUtc is { } expires ? PasswordAgeResult.DaysUntil(expires, Now)
        : Result.DaysLeft;

    /// <summary>Gets whether a status is known.</summary>
    public bool IsValid => Result.HasData;

    /// <summary>Gets the headline shown on the status card.</summary>
    public string DaysLeftText => Result.MustChange ? "Change now"
        : Result.NeverExpires ? "No expiry"
        : DaysLeft switch
        {
            null => "Unknown",
            < 0 => "Expired",
            0 => "Today",
            1 => "1 day",
            var days => $"{days} days"
        };

    /// <summary>Gets the caption shown below the headline.</summary>
    public string StatusText => Result.MustChange ? "Must be changed at next sign-in"
        : Result.NeverExpires ? "Password does not expire"
        : DaysLeft is null ? "Not available"
        : $"{(DaysLeft < 0 ? "Expired" : "Expires")} {ExpiryDate}{(Result.IsEstimated ? " (estimated)" : string.Empty)}".Trim();

    /// <summary>Gets whether the user should act soon.</summary>
    public bool NeedsAttention => Result.MustChange || DaysLeft < 0 || (NotifyDays > 0 && DaysLeft <= NotifyDays);

    /// <summary>Gets whether the password has expired or is about to.</summary>
    public bool IsCritical => Result.MustChange || DaysLeft <= 3;

    /// <summary>Gets a one-line warning, or an empty string when no action is needed.</summary>
    public string AttentionText
    {
        get
        {
            if (!NeedsAttention) return string.Empty;
            var verb = Result.IsEstimated ? "should expire" : "expires";
            return Result.MustChange ? "Your password must be changed."
                : DaysLeft switch
                {
                    < 0 => Result.IsEstimated ? "Your password has probably expired." : "Your password has expired.",
                    0 => $"Your password {verb} today.",
                    1 => $"Your password {verb} tomorrow.",
                    var days => $"Your password {verb} in {days} days."
                };
        }
    }

    // The interface is English, so month names must not follow the Windows display language.
    private string ExpiryDate
    {
        get
        {
            if (Result.ExpiresUtc is not { } expires) return string.Empty;
            var local = expires.ToLocalTime();
            return local.ToString(local.Year == Now.ToLocalTime().Year ? "d MMM" : "d MMM yyyy", CultureInfo.InvariantCulture);
        }
    }
}
