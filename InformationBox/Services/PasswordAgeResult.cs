using System;

namespace InformationBox.Services;

/// <summary>
/// Result of a password age lookup.
/// </summary>
/// <param name="LastChangedUtc">When the password was last changed.</param>
/// <param name="PolicyDays">Configured maximum password age, used when the directory gives no expiry date.</param>
/// <param name="DaysLeft">Days remaining until expiry; negative when expired.</param>
/// <param name="NeverExpires">Whether the password does not expire.</param>
public sealed record PasswordAgeResult(DateTimeOffset? LastChangedUtc, int? PolicyDays, int? DaysLeft, bool NeverExpires = false)
{
    /// <summary>Gets when the password expires.</summary>
    public DateTimeOffset? ExpiresUtc { get; init; }

    /// <summary>Gets whether the password must be changed at the next sign-in.</summary>
    public bool MustChange { get; init; }

    /// <summary>Gets whether the expiry was calculated from configured policy instead of read from the directory.</summary>
    public bool IsEstimated { get; init; }

    /// <summary>Gets whether the lookup returned anything worth showing.</summary>
    public bool HasData => NeverExpires || MustChange || DaysLeft.HasValue;

    /// <summary>
    /// Keeps an exact answer from the directory when a later lookup could only estimate the expiry of the same password,
    /// for example after leaving the company network.
    /// </summary>
    internal static PasswordAgeResult PreferExact(PasswordAgeResult? previous, PasswordAgeResult next) =>
        previous is { HasData: true, IsEstimated: false, MustChange: false } && next.IsEstimated &&
        previous.LastChangedUtc is { } before && next.LastChangedUtc is { } after &&
        (after - before).Duration() < TimeSpan.FromHours(1) // The change reaches Entra ID with the next sync.
            ? previous
            : next;

    /// <summary>Creates a result for a known or estimated expiry date.</summary>
    internal static PasswordAgeResult FromExpiry(
        DateTimeOffset? lastChanged, int? policyDays, DateTimeOffset expires, bool isEstimated, DateTimeOffset now) =>
        new(lastChanged, policyDays, DaysUntil(expires, now)) { ExpiresUtc = expires, IsEstimated = isEstimated };

    /// <summary>
    /// Estimates expiry from the configured maximum age. Zero days means passwords do not expire.
    /// </summary>
    internal static PasswordAgeResult Estimate(DateTimeOffset? lastChanged, int policyDays, DateTimeOffset now)
    {
        if (policyDays <= 0)
        {
            return new PasswordAgeResult(lastChanged, null, null, NeverExpires: true) { IsEstimated = true };
        }

        return lastChanged is null
            ? new PasswordAgeResult(null, policyDays, null)
            : FromExpiry(lastChanged, policyDays, lastChanged.Value.AddDays(policyDays), isEstimated: true, now);
    }

    /// <summary>
    /// Interprets the Active Directory attributes of the signed-in user.
    /// </summary>
    /// <param name="pwdLastSet">Raw <c>pwdLastSet</c>; zero means the password must be changed.</param>
    /// <param name="userAccountControl">Raw <c>userAccountControl</c>.</param>
    /// <param name="computedExpiry">Raw <c>msDS-UserPasswordExpiryTimeComputed</c>, which includes fine-grained policies.</param>
    /// <param name="policyDays">Configured fallback used when the domain returns no computed expiry.</param>
    /// <param name="now">Current time.</param>
    internal static PasswordAgeResult FromDirectory(
        long? pwdLastSet, int? userAccountControl, long? computedExpiry, int policyDays, DateTimeOffset now)
    {
        var lastChanged = FromFileTime(pwdLastSet);
        if (userAccountControl is int uac && (uac & ActiveDirectoryConstants.DontExpirePassword) != 0)
        {
            return new PasswordAgeResult(lastChanged, null, null, NeverExpires: true);
        }

        if (pwdLastSet == 0)
        {
            return new PasswordAgeResult(null, null, null) { MustChange = true };
        }

        if (computedExpiry is long raw)
        {
            return FromFileTime(raw) is { } expires
                ? FromExpiry(lastChanged, null, expires, isEstimated: false, now)
                : new PasswordAgeResult(lastChanged, null, null, NeverExpires: true);
        }

        return Estimate(lastChanged, policyDays, now);
    }

    /// <summary>Counts local calendar days, so "1 day" always means tomorrow.</summary>
    internal static int DaysUntil(DateTimeOffset expires, DateTimeOffset now)
    {
        var days = (expires.ToLocalTime().Date - now.ToLocalTime().Date).Days;
        return expires <= now ? Math.Min(days, -1) : days;
    }

    // Active Directory uses 0 and Int64.MaxValue for "no date".
    private static DateTimeOffset? FromFileTime(long? value) =>
        value is > 0 && value < DateTime.MaxValue.ToFileTimeUtc()
            ? DateTimeOffset.FromFileTime(value.Value).ToUniversalTime()
            : null;
}
