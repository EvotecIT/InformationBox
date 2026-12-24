using System;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;

namespace InformationBox.Services;

/// <summary>
/// Provides snapshot information about the active network connection.
/// </summary>
public static class NetworkInfoProvider
{
    /// <summary>
    /// Captures the current preferred network adapter, connection type, VPN status, and addressing info.
    /// </summary>
    /// <returns>A snapshot describing the current network connection.</returns>
    public static NetworkStatus GetCurrentStatus()
    {
        var up = NetworkInterface.GetAllNetworkInterfaces()
            .Where(ni => ni.OperationalStatus == OperationalStatus.Up && ni.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .ToArray();
        var isVpn = up.Any(ni => IsVpnAdapter(ni.NetworkInterfaceType, ni.Description));

        // A Hyper-V external switch takes over the gateway of the physical adapter, so virtual
        // adapters count when they have one. Host-only and container switches do not.
        var active = up
            .Select(ni => (Adapter: ni, HasGateway: HasGateway(ni), IsVirtual: IsVirtualAdapter(ni)))
            .Where(c => c.HasGateway || !c.IsVirtual)
            .OrderByDescending(c => c.HasGateway)
            .ThenBy(c => c.IsVirtual)
            .ThenByDescending(c => Priority(c.Adapter.NetworkInterfaceType))
            .Select(c => c.Adapter)
            .FirstOrDefault();

        if (active is null)
        {
            return new NetworkStatus("Offline", null, null, null, false);
        }

        var ip = active.GetIPProperties()
            .UnicastAddresses
            .FirstOrDefault(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?
            .Address
            .ToString();

        var connectionType = IsVpnAdapter(active.NetworkInterfaceType, active.Description)
            ? "VPN"
            : Describe(active.NetworkInterfaceType);
        var ssid = active.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? TryGetWifiSsid() : null;
        return new NetworkStatus(connectionType, active.Name, ssid, ip, isVpn);
    }

    /// <summary>
    /// Recognizes VPN connections, including clients that present themselves as ordinary Ethernet adapters.
    /// </summary>
    internal static bool IsVpnAdapter(NetworkInterfaceType type, string description)
    {
        bool Has(string text) => description.Contains(text, StringComparison.OrdinalIgnoreCase);
        if (NotVpnDescriptions.Any(Has))
        {
            return false;
        }

        return type is NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel || VpnDescriptions.Any(Has);
    }

    // IPv6 transition adapters and driver plumbing exist on machines that have no VPN.
    private static readonly string[] NotVpnDescriptions =
        { "Teredo", "ISATAP", "6to4", "IP-HTTPS", "WAN Miniport", "Lightweight Filter", "Packet Scheduler", "-WFP " };

    private static readonly string[] VpnDescriptions =
    {
        "VPN", "WireGuard", "Wintun", "TAP-Windows", "PANGP", "AnyConnect", "Cisco Secure Client", "Fortinet",
        "Juniper Networks", "Pulse Secure", "Check Point", "SonicWall", "F5 Networks", "NordLynx", "Tailscale"
    };

    private static bool IsVirtualAdapter(NetworkInterface ni) =>
        ni.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
        IsVpnAdapter(ni.NetworkInterfaceType, ni.Description);

    private static bool HasGateway(NetworkInterface ni) =>
        ni.GetIPProperties().GatewayAddresses.Any(g =>
            !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.IPv6Any));

    private static int Priority(NetworkInterfaceType type) => type switch
    {
        // Windows prefers a wired connection over Wi-Fi when both are up.
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet => 3,
        NetworkInterfaceType.Wireless80211 => 2,
        NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp => 1,
        _ => 0
    };

    private static string Describe(NetworkInterfaceType type) => type switch
    {
        NetworkInterfaceType.Wireless80211 => "Wi-Fi",
        NetworkInterfaceType.Ethernet => "Ethernet",
        NetworkInterfaceType.GigabitEthernet => "Ethernet",
        NetworkInterfaceType.Tunnel => "VPN",
        NetworkInterfaceType.Ppp => "VPN",
        _ => type.ToString()
    };

    private static string? TryGetWifiSsid()
    {
        try
        {
            var psi = new ProcessStartInfo(
                System.IO.Path.Combine(Environment.SystemDirectory, "netsh.exe"), "wlan show interfaces")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return null;
            }

            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(1500);

            foreach (var rawLine in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var line = rawLine.Trim();
                if (line.StartsWith("SSID", StringComparison.OrdinalIgnoreCase) &&
                    !line.StartsWith("SSID BSSID", StringComparison.OrdinalIgnoreCase))
                {
                    var idx = line.IndexOf(':');
                    if (idx > -1)
                    {
                        return line[(idx + 1)..].Trim();
                    }
                }
            }
        }
        catch
        {
            // ignore and fallback
        }

        return null;
    }
}

/// <summary>
/// Represents the current network connection snapshot used by the UI.
/// </summary>
/// <param name="ConnectionType">Friendly description of the medium (Wi-Fi, Ethernet, VPN, etc.).</param>
/// <param name="AdapterName">System-provided name of the adapter.</param>
/// <param name="Ssid">Wi-Fi SSID when connected wirelessly.</param>
/// <param name="Ipv4Address">Primary IPv4 address, if available.</param>
/// <param name="IsVpn">True when the adapter indicates a VPN connection.</param>
public sealed record NetworkStatus(
    string ConnectionType,
    string? AdapterName,
    string? Ssid,
    string? Ipv4Address,
    bool IsVpn);
