using System;
using System.Threading;
using System.Threading.Tasks;
using InformationBox.Config;

namespace InformationBox.Services;

/// <summary>
/// Reads password expiry for domain accounts from on-premises Active Directory.
/// Used when Microsoft Graph is not configured or not available.
/// </summary>
public sealed class LdapPasswordAgeProvider : IPasswordAgeProvider
{
    /// <inheritdoc />
    public async Task<PasswordAgeResult> GetAsync(
        PasswordPolicy policy,
        TenantContext tenantContext,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await DirectoryPasswordReader.ReadAsync(policy.OnPremDays, cancellationToken).ConfigureAwait(false)
                   ?? new PasswordAgeResult(null, null, null);
        }
        catch (Exception ex)
        {
            Logger.Info($"LDAP password status unavailable: {ex.Message}");
            return new PasswordAgeResult(null, null, null);
        }
    }
}
