using System;
using System.Threading;
using System.Threading.Tasks;
using InformationBox.Config;

namespace InformationBox.Services;

/// <summary>
/// Reads the signed-in profile from Microsoft Graph and works out password expiry.
/// </summary>
/// <remarks>
/// Passwords of synced accounts are governed by Active Directory, and Entra ID normally marks them
/// as never expiring. Their status is therefore read from a domain controller, and only estimated
/// from the configured maximum age when none can be reached. Graph has no expiry date for
/// cloud-only accounts, so those are always estimated.
/// </remarks>
public sealed class GraphPasswordAgeProvider : IPasswordAgeProvider
{
    private readonly IGraphClient _graphClient;
    private readonly Func<int, CancellationToken, Task<PasswordAgeResult?>> _readDirectory;

    /// <summary>
    /// Gets the identity from the last successful Graph call, or <c>null</c>.
    /// </summary>
    public UserIdentity? LastIdentity { get; private set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="GraphPasswordAgeProvider"/> class.
    /// </summary>
    /// <param name="graphClient">Graph client used to query the /me endpoint.</param>
    public GraphPasswordAgeProvider(IGraphClient graphClient) : this(graphClient, DirectoryPasswordReader.ReadAsync) { }

    internal GraphPasswordAgeProvider(
        IGraphClient graphClient, Func<int, CancellationToken, Task<PasswordAgeResult?>> readDirectory)
    {
        _graphClient = graphClient;
        _readDirectory = readDirectory;
    }

    /// <inheritdoc />
    public async Task<PasswordAgeResult> GetAsync(
        PasswordPolicy policy,
        TenantContext tenantContext,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var me = await _graphClient.GetMeAsync(cancellationToken).ConfigureAwait(false);
            if (me is null)
            {
                return new PasswordAgeResult(null, null, null);
            }

            LastIdentity = UserIdentity.FromGraph(me);
            var synced = me.OnPremisesSyncEnabled == true;
            if (synced && await TryReadDirectoryAsync(policy.OnPremDays, cancellationToken).ConfigureAwait(false) is { HasData: true } directory)
            {
                return directory;
            }

            var result = !synced && me.PasswordNeverExpires
                ? new PasswordAgeResult(me.LastPasswordChangeDateTime, null, null, NeverExpires: true)
                : PasswordAgeResult.Estimate(
                    me.LastPasswordChangeDateTime, synced ? policy.OnPremDays : policy.CloudDays, DateTimeOffset.UtcNow);
            Logger.Info($"Graph password status: synced={synced} expires={result.ExpiresUtc:u} estimated={result.IsEstimated} neverExpires={result.NeverExpires}");
            return result;
        }
        catch (Exception ex)
        {
            Logger.Error("Graph password status failed", ex);
            return new PasswordAgeResult(null, null, null);
        }
    }

    private async Task<PasswordAgeResult?> TryReadDirectoryAsync(int policyDays, CancellationToken cancellationToken)
    {
        try
        {
            return await _readDirectory(policyDays, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.Info($"No domain controller reachable; estimating password expiry: {ex.Message}");
            return null;
        }
    }
}
