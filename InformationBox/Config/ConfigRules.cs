using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using InformationBox.Config.Fixes;
using InformationBox.Services;

namespace InformationBox.Config;

/// <summary>
/// Finds values that have the right type but won't work, such as an address without <c>https://</c>.
/// </summary>
internal static class ConfigRules
{
    internal static void Check(AppConfig config, Action<string, string> report)
    {
        CheckSections(string.Empty, config.Branding, config.PasswordPolicy, config.Links, config.LocalSites,
            config.Zones, config.Zone, config.InfoRows, report);
        if (config.Auth.ClientId.Length > 0 && !Guid.TryParse(config.Auth.ClientId, out _))
        {
            report("auth.clientId", "must be the application (client) ID of the app registration, a GUID.");
        }

        var known = FixRegistry.BuildFixes(Array.Empty<FixAction>()).Select(fix => fix.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < config.Fixes.Count; i++)
        {
            if (config.Fixes[i].Id is not { } id || !known.Contains(id))
            {
                report($"fixes[{i}].id", "is not a built-in action. The entry is ignored.");
            }
            else if (config.Fixes.Take(i).Any(fix => id.Equals(fix.Id, StringComparison.OrdinalIgnoreCase)))
            {
                report($"fixes[{i}].id", $"\"{id}\" is listed more than once. The last entry is used.");
            }
        }

        foreach (var (tenant, settings) in config.TenantOverrides)
        {
            var path = $"tenantOverrides.{tenant}";
            if (!Guid.TryParse(tenant, out _))
            {
                report(path, "must be a tenant ID, a GUID.");
            }

            CheckSections(path + ".", settings.Branding, settings.PasswordPolicy, settings.Links, settings.LocalSites,
                settings.Zones, settings.Zone, settings.InfoRows, report);
        }
    }

    private static void CheckSections(string prefix, Branding? branding, PasswordPolicy? password, IReadOnlyList<LinkEntry>? links,
        IReadOnlyList<LocalSite>? sites, IReadOnlyList<ZoneMapping>? zones, InfoField? zone, IReadOnlyList<InfoField>? rows,
        Action<string, string> report)
    {
        if (branding is not null)
        {
            if (!ThemeManager.AvailableThemes.Contains(branding.Theme, StringComparer.OrdinalIgnoreCase))
            {
                report(prefix + "branding.theme", $"must be one of {string.Join(", ", ThemeManager.AvailableThemes)}. Light is used instead.");
            }

            if (!string.IsNullOrWhiteSpace(branding.PrimaryColor) && !IsColor(branding.PrimaryColor))
            {
                report(prefix + "branding.primaryColor", "must be a color such as #2563eb.");
            }

            if (!string.IsNullOrWhiteSpace(branding.SupportEmail) && !MailAddress.TryCreate(branding.SupportEmail, out _))
            {
                report(prefix + "branding.supportEmail", "is not an email address.");
            }
        }

        if (!string.IsNullOrWhiteSpace(password?.ChangeUrl))
        {
            CheckUrl(prefix + "passwordPolicy.changeUrl", password.ChangeUrl);
        }

        CheckEach("links", links, (path, link) =>
        {
            Require(path + ".name", link.Name);
            CheckUrl(path + ".url", link.Url);
        });
        CheckEach("localSites", sites, (path, site) =>
        {
            Require(path + ".label", site.Label);
            CheckUrl(path + ".url", site.Url);
        });
        CheckEach("zones", zones, (path, mapping) =>
        {
            Require(path + ".domain", mapping.Domain);
            Require(path + ".zone", mapping.Zone);
        });
        CheckEach("infoRows", rows, (path, row) =>
        {
            Require(path + ".label", row.Label);
            CheckKey(path, row);
        });
        if (zone is not null)
        {
            CheckKey(prefix + "zone", zone);
        }

        void CheckEach<T>(string name, IReadOnlyList<T>? items, Action<string, T> check)
        {
            for (var i = 0; i < items?.Count; i++)
            {
                check($"{prefix}{name}[{i}]", items[i]);
            }
        }

        void Require(string path, string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                report(path, "is missing.");
            }
        }

        void CheckUrl(string path, string url)
        {
            if (!UrlLauncher.IsAllowedDestination(url))
            {
                report(path, "must be a full address that starts with https:// or http:// and contains no password.");
            }
        }

        void CheckKey(string path, InfoField field)
        {
            if (!string.IsNullOrWhiteSpace(field.RegistryKey) && !InfoFieldReader.IsSupportedKey(field.RegistryKey))
            {
                report(path + ".registryKey", @"must start with HKLM\ or HKCU\.");
            }
        }
    }

    private static bool IsColor(string value)
    {
        try
        {
            return System.Windows.Media.ColorConverter.ConvertFromString(value) is not null;
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException)
        {
            return false;
        }
    }
}
