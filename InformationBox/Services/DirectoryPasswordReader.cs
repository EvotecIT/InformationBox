using System;
using System.DirectoryServices;
using System.DirectoryServices.ActiveDirectory;
using System.Threading;
using System.Threading.Tasks;

namespace InformationBox.Services;

/// <summary>
/// Reads password attributes of the signed-in user from on-premises Active Directory.
/// </summary>
internal static class DirectoryPasswordReader
{
    /// <summary>
    /// Returns the password status, or <c>null</c> when the user is not in the directory.
    /// Throws when no domain controller can be reached.
    /// </summary>
    internal static Task<PasswordAgeResult?> ReadAsync(int policyDays, CancellationToken cancellationToken) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var domain = Domain.GetCurrentDomain();
        using var root = domain.GetDirectoryEntry();
        using var searcher = new DirectorySearcher(root)
        {
            Filter = $"(sAMAccountName={EscapeLdap(Environment.UserName)})",
            ClientTimeout = ExecutionTimeouts.LdapClient
        };
        searcher.PropertiesToLoad.AddRange(new[] { "pwdLastSet", "userAccountControl", "msDS-UserPasswordExpiryTimeComputed" });

        var result = searcher.FindOne();
        if (result is null)
        {
            Logger.Info("LDAP: signed-in user not found in the domain");
            return null;
        }

        T? Value<T>(string name) where T : struct =>
            result.Properties[name] is { Count: > 0 } values && values[0] is T value ? value : null;

        var status = PasswordAgeResult.FromDirectory(
            Value<long>("pwdLastSet"),
            Value<int>("userAccountControl"),
            Value<long>("msDS-UserPasswordExpiryTimeComputed"),
            policyDays,
            DateTimeOffset.UtcNow);
        Logger.Info($"LDAP password status: expires={status.ExpiresUtc:u} estimated={status.IsEstimated} neverExpires={status.NeverExpires} mustChange={status.MustChange}");
        return status;
    }, cancellationToken);

    private static string EscapeLdap(string value) =>
        value.Replace("\\", "\\5c").Replace("*", "\\2a").Replace("(", "\\28").Replace(")", "\\29").Replace("\0", "\\00");
}
