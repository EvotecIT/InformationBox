using System;
using System.Collections.Generic;
using System.Linq;
using InformationBox.Config;

namespace InformationBox.Services;

/// <summary>
/// Works out which zone the user belongs to.
/// </summary>
internal static class ZoneResolver
{
    /// <summary>
    /// Returns the zone, or an empty string when it isn't known.
    /// A zone set on the computer wins. Otherwise the domains are tried in order.
    /// </summary>
    internal static string Resolve(AppConfig config, IReadOnlyList<string> domains) =>
        InfoFieldReader.Read(config.Zone)
        ?? domains.Select(domain => Match(config.Zones, domain)).FirstOrDefault(zone => zone is not null)
        ?? config.Zone.Fallback?.Trim()
        ?? string.Empty;

    /// <summary>
    /// Lists the domains to look up: the sign-in domain first, then the Windows domain.
    /// </summary>
    internal static IReadOnlyList<string> GetDomains(string? userPrincipalName, string? windowsDomain) =>
        new[] { userPrincipalName is { } upn && upn.Contains('@') ? upn[(upn.LastIndexOf('@') + 1)..] : null, windowsDomain }
            .Where(domain => !string.IsNullOrWhiteSpace(domain))
            .Select(domain => domain!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    // An entry also covers its subdomains, and the most specific entry wins.
    private static string? Match(IReadOnlyList<ZoneMapping> zones, string domain) =>
        zones.Select(zone => (Domain: zone.Domain.Trim().TrimStart('*', '@', '.'), Zone: zone.Zone.Trim()))
            .Where(zone => zone.Domain.Length > 0 && zone.Zone.Length > 0 &&
                (domain.Equals(zone.Domain, StringComparison.OrdinalIgnoreCase) ||
                 domain.EndsWith("." + zone.Domain, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(zone => zone.Domain.Length)
            .Select(zone => zone.Zone)
            .FirstOrDefault();
}
