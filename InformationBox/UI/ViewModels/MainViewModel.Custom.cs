using System;
using System.Collections.Generic;
using System.Linq;
using InformationBox.Config;
using InformationBox.Services;

namespace InformationBox.UI.ViewModels;

/// <summary>
/// The zone and everything else an organization adds to the window through its configuration.
/// </summary>
public sealed partial class MainViewModel
{
    private IReadOnlyList<InfoRow> _customRows = Array.Empty<InfoRow>();
    private string? _loggedZone;

    /// <summary>
    /// Gets the heading of the text from IT.
    /// </summary>
    public string SupportInfoTitle => Config.SupportInfo.Title;

    /// <summary>
    /// Gets the text from IT shown on the Support tab.
    /// </summary>
    public string SupportInfoText => Config.SupportInfo.Text.Trim();

    /// <summary>
    /// Gets whether IT has provided a text.
    /// </summary>
    public bool HasSupportInfo => SupportInfoText.Length > 0;

    // The sign-in name can arrive after the window opens, so this runs again whenever it changes.
    private void UpdateCustomInfo()
    {
        var domains = ZoneResolver.GetDomains(_identity?.UserPrincipalName, Environment.GetEnvironmentVariable("USERDNSDOMAIN"));
        CurrentZone = ZoneResolver.Resolve(Config, domains);
        LogZone(domains);

        LocalSites = Config.LocalSites
            .Where(s => s.Visible && (string.IsNullOrWhiteSpace(s.Zone) || s.Zone.Trim().Equals(CurrentZone, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(s => s.Order)
            .ToArray();

        var rows = new List<InfoRow>();
        if (HasZone && !string.IsNullOrWhiteSpace(Config.Zone.Label))
        {
            rows.Add(new(Config.Zone.Label, CurrentZone));
        }

        rows.AddRange(Config.InfoRows
            .Where(field => !string.IsNullOrWhiteSpace(field.Label))
            .Select(field => new InfoRow(field.Label, InfoFieldReader.Read(field) ?? field.Fallback))
            .Where(row => !string.IsNullOrWhiteSpace(row.Value)));
        _customRows = rows;
        if (_currentTenant is { } tenant)
        {
            StatusDeviceRows = BuildStatusDeviceRows(tenant);
        }

        OnPropertyChanged(nameof(CurrentZone));
        OnPropertyChanged(nameof(HasZone));
        OnPropertyChanged(nameof(HeaderSubtitle));
        OnPropertyChanged(nameof(LocalSites));
        OnPropertyChanged(nameof(HasLocalSites));
        OnPropertyChanged(nameof(StatusDeviceRows));
        OnPropertyChanged(nameof(HelpReport));
    }

    private void LogZone(IReadOnlyList<string> domains)
    {
        if (Config.Zones.Count == 0)
        {
            return;
        }

        var message = $"Zone: {(HasZone ? CurrentZone : "none")} (domains checked: {(domains.Count == 0 ? "none" : string.Join(", ", domains))})";
        if (message != _loggedZone)
        {
            _loggedZone = message;
            Logger.Info(message);
        }
    }
}
