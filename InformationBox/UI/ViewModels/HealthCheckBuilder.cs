using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using InformationBox.Config;
using InformationBox.Services;
using Microsoft.Win32;

namespace InformationBox.UI.ViewModels;

/// <summary>
/// Builds a lightweight, non-admin health summary for display in the UI.
/// </summary>
public static class HealthCheckBuilder
{
    public const string JoinStateLabel = "Join state";
    public const string ConnectionLabel = "Connection";
    public const string VpnLabel = "VPN";
    public const string UptimeLabel = "Uptime";
    public const string DiskSpaceLabel = "Disk space";
    public const string WindowsUpdateLabel = "Windows Update";
    /// <summary>Row label for a pending restart.</summary>
    public const string RestartPendingLabel = "Restart pending";

    internal const string Checking = "Checking...";
    private const string Unreachable = "Unreachable";

    /// <summary>Row label for the OneDrive client.</summary>
    public const string OneDriveLabel = "OneDrive";

    public const string IntuneEnrolledLabel = "Intune enrolled";
    public const string IntuneLastSyncLabel = "Intune last sync";

    /// <summary>
    /// Builds placeholder rows while a background refresh is running.
    /// </summary>
    public static IReadOnlyList<InfoRow> BuildPlaceholder(TenantContext? tenant, HealthOptions? options = null)
    {
        var rows = new List<InfoRow>
        {
            new(ConnectionLabel, Checking),
            new(VpnLabel, Checking),
            new(UptimeLabel, Checking)
        };

        if (options is not null)
        {
            foreach (var target in options.PingTargets)
            {
                if (string.IsNullOrWhiteSpace(target.Target))
                {
                    continue;
                }

                var name = string.IsNullOrWhiteSpace(target.Name) ? target.Target : target.Name;
                rows.Add(new InfoRow(name, Checking));
            }
        }

        rows.Add(new InfoRow(DiskSpaceLabel, Checking));
        rows.Add(new InfoRow(WindowsUpdateLabel, Checking));
        rows.Add(new InfoRow(RestartPendingLabel, Checking));
        rows.Add(new InfoRow(IntuneEnrolledLabel, Checking));

        return WithJoinState(rows.AsReadOnly(), tenant);
    }

    /// <summary>
    /// Ensures the join state row is present and reflects the current tenant context.
    /// </summary>
    public static IReadOnlyList<InfoRow> WithJoinState(IReadOnlyList<InfoRow> rows, TenantContext? tenant)
    {
        var joinType = InfoCardViewModel.DescribeJoinType(tenant?.JoinType ?? TenantJoinType.Unknown);
        var list = rows.ToList();

        var idx = list.FindIndex(r => string.Equals(r.Label, JoinStateLabel, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            list[idx] = list[idx] with { Value = joinType };
        }
        else
        {
            list.Insert(0, new InfoRow(JoinStateLabel, joinType));
        }

        return list.AsReadOnly();
    }

    /// <summary>
    /// Performs the configured health checks (best-effort, no elevation required).
    /// </summary>
    public static async Task<IReadOnlyList<InfoRow>> BuildAsync(
        NetworkStatus network,
        TenantContext? tenant,
        string systemDirectory,
        HealthOptions options,
        Func<string, int, CancellationToken, Task<long?>>? pingAsync,
        Func<string, DriveInfo>? driveInfoFactory,
        Func<string?>? readWindowsUpdateLastSuccessTime,
        CancellationToken cancellationToken)
    {
        // Explicit null checks keep this resilient even if upstream inputs change.
        var connectionType = string.IsNullOrWhiteSpace(network.ConnectionType) ? "Unknown" : network.ConnectionType;

        var restart = BuildRestartRow();
        var pings = await BuildPingRowsAsync(options, pingAsync, cancellationToken).ConfigureAwait(false);

        // Many company networks block ping, so a failed ping alone is not a problem.
        var internetMissing = pings.All(r => r.Value == Unreachable) && IsConnectedToInternet() == false;

        var rows = new List<InfoRow>
        {
            BuildConnectionRow(connectionType, FindConnectionIssue(network, internetMissing)),
            new(VpnLabel, network.IsVpn ? "Connected" : "Not connected"),
            BuildUptimeRow(TimeSpan.FromMilliseconds(Environment.TickCount64), restart.Issue is not null)
        };

        rows.AddRange(pings);
        rows.Add(BuildDiskRow(systemDirectory, driveInfoFactory));
        rows.Add(BuildWindowsUpdateRow(readWindowsUpdateLastSuccessTime));
        rows.Add(restart);
        rows.AddRange(BuildIntuneRows());
        if (IsOneDriveStopped())
        {
            rows.Add(BuildOneDriveRow());
        }

        return WithJoinState(rows.AsReadOnly(), tenant);
    }

    private static InfoRow BuildConnectionRow(string connectionType, HealthIssue? issue) =>
        new(ConnectionLabel, connectionType, issue, IsGood: issue is null && connectionType != "Unknown");

    private static async Task<IReadOnlyList<InfoRow>> BuildPingRowsAsync(
        HealthOptions options,
        Func<string, int, CancellationToken, Task<long?>>? pingAsync,
        CancellationToken cancellationToken)
    {
        if (options.PingTimeoutMs <= 0 || options.PingTargets.Count == 0)
        {
            return Array.Empty<InfoRow>();
        }

        pingAsync ??= DefaultPingAsync;

        var rows = new List<InfoRow>();
        var timeout = Math.Max(1, options.PingTimeoutMs);

        foreach (var target in options.PingTargets)
        {
            if (string.IsNullOrWhiteSpace(target.Target))
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var name = string.IsNullOrWhiteSpace(target.Name) ? target.Target : target.Name;

            long? ms = null;
            try
            {
                ms = await pingAsync(target.Target, timeout, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                ms = null;
            }

            rows.Add(new InfoRow(name, ms.HasValue ? $"OK ({ms.Value} ms)" : Unreachable, IsGood: ms.HasValue));
        }

        return rows;
    }

    private static async Task<long?> DefaultPingAsync(string hostOrIp, int timeoutMs, CancellationToken cancellationToken)
    {
        using var ping = new Ping();
        var reply = await ping.SendPingAsync(hostOrIp, timeoutMs).WaitAsync(cancellationToken).ConfigureAwait(false);
        return reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
    }

    private static InfoRow BuildDiskRow(string systemDirectory, Func<string, DriveInfo>? driveInfoFactory)
    {
        try
        {
            driveInfoFactory ??= drive => new DriveInfo(drive);
            var systemDrive = string.IsNullOrWhiteSpace(systemDirectory) ? "C:" : systemDirectory[..2];
            var di = driveInfoFactory(systemDrive);
            return BuildDiskRow(di.TotalFreeSpace, di.TotalSize);
        }
        catch
        {
            return new InfoRow(DiskSpaceLabel, "Unknown");
        }
    }

    internal static InfoRow BuildDiskRow(long freeBytes, long totalBytes)
    {
        const double gigabyte = 1024d * 1024 * 1024;
        var free = freeBytes / gigabyte;
        var percent = totalBytes > 0 ? freeBytes * 100.0 / totalBytes : 0;

        // A percentage alone would call a large, half-empty disk full.
        var isLow = free < 5 || (percent < 10 && free < 25);
        return new InfoRow(
            DiskSpaceLabel,
            $"{(isLow ? "Low space" : "OK")} ({free:0} GB, {percent:0}% free)",
            isLow
                ? new HealthIssue(
                    "disk-space",
                    $"This computer is almost full: {free:0} GB left.",
                    "Remove files or apps you no longer need. Updates and apps can fail when the disk is full.",
                    "clear-temp-files", "Open storage settings", "ms-settings:storagesense")
                : null,
            IsGood: !isLow);
    }

    internal static HealthIssue? FindConnectionIssue(NetworkStatus network, bool internetMissing)
    {
        if (network.ConnectionType == "Offline")
        {
            return new HealthIssue(
                "offline",
                "You're not connected to a network.",
                "Check the network cable, or turn on Wi-Fi and choose a network.",
                SettingsText: "Open network settings", SettingsUrl: "ms-settings:network-status",
                Notify: false); // Often intended, and Windows shows it itself.
        }

        if (network.Ipv4Address?.StartsWith("169.254.", StringComparison.Ordinal) == true)
        {
            return new HealthIssue(
                "no-address",
                "The network didn't give this computer an address.",
                "Request a new address. If that doesn't help, reconnect the cable or Wi-Fi.",
                "release-renew-ip", "Open network settings", "ms-settings:network-status");
        }

        return internetMissing
            ? new HealthIssue(
                "no-internet",
                "You're connected to a network, but there is no internet access.",
                "If this is a public or guest network, sign in to it first. Otherwise reconnect and test again.",
                "test-connectivity", "Open network settings", "ms-settings:network-status")
            : null;
    }

    internal static InfoRow BuildUptimeRow(TimeSpan uptime, bool restartPending) =>
        new(UptimeLabel, FormatUptime(uptime),
            // One request to restart is enough.
            uptime.TotalDays >= 14 && !restartPending
                ? new HealthIssue(
                    "restart",
                    $"This computer hasn't been restarted for {(int)uptime.TotalDays} days.",
                    "Save your work and choose Restart. Shut down doesn't fully restart Windows.")
                : null,
            IsGood: uptime.TotalDays < 14);

    // Returns null when Windows can't tell.
    private static bool? IsConnectedToInternet()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B")); // Network List Manager
            return type is not null && Activator.CreateInstance(type) is { } manager
                ? (bool)((dynamic)manager).IsConnectedToInternet
                : null;
        }
        catch
        {
            return null;
        }
    }

    // Only a work account that is set up counts. Not using OneDrive is not a problem.
    private static bool IsOneDriveStopped()
    {
        try
        {
            using var account = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts\Business1");
            if (string.IsNullOrWhiteSpace(account?.GetValue("UserEmail") as string))
            {
                return false;
            }

            using var current = Process.GetCurrentProcess();
            var processes = Process.GetProcessesByName("OneDrive");
            var running = processes.Any(p => p.SessionId == current.SessionId);
            Array.ForEach(processes, p => p.Dispose());
            return !running;
        }
        catch
        {
            return false;
        }
    }

    internal static InfoRow BuildOneDriveRow() =>
        new(OneDriveLabel, "Not running", new HealthIssue(
            "onedrive-stopped",
            "OneDrive isn't running.",
            "Your latest changes aren't being saved to the cloud. Start it again.",
            "restart-onedrive"));

    private static InfoRow BuildWindowsUpdateRow(Func<string?>? readWindowsUpdateLastSuccessTime)
    {
        try
        {
            var last = readWindowsUpdateLastSuccessTime?.Invoke() ?? ReadWindowsUpdateLastSuccessTime();
            return new InfoRow(WindowsUpdateLabel, string.IsNullOrWhiteSpace(last) ? "Unknown" : last);
        }
        catch
        {
            return new InfoRow(WindowsUpdateLabel, "Unknown");
        }
    }

    private static string? ReadWindowsUpdateLastSuccessTime()
    {
        // The older "Results\Install" registry values are no longer written by current Windows versions.
        var type = Type.GetTypeFromProgID("Microsoft.Update.AutoUpdate");
        if (type is null || Activator.CreateInstance(type) is not { } updater)
        {
            return null;
        }

        dynamic results = ((dynamic)updater).Results;
        return FormatUpdateTime("Installed", results.LastInstallationSuccessDate as DateTime?)
               ?? FormatUpdateTime("Checked", results.LastSearchSuccessDate as DateTime?);
    }

    private static string? FormatUpdateTime(string verb, DateTime? utc) =>
        utc is { Year: > 2000 } value
            ? $"{verb} {DateTime.SpecifyKind(value, DateTimeKind.Utc).ToLocalTime():g}"
            : null;

    private static InfoRow BuildRestartRow()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var update = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            using var servicing = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            return BuildRestartRow(update is not null || servicing is not null);
        }
        catch
        {
            return new InfoRow(RestartPendingLabel, "Unknown");
        }
    }

    internal static InfoRow BuildRestartRow(bool pending) => pending
        ? new InfoRow(RestartPendingLabel, "Yes, restart to finish updates", new HealthIssue(
            "restart",
            "Windows needs a restart to finish installing updates.",
            "Save your work and choose Update and restart, or Restart, from the Start menu."))
        : new InfoRow(RestartPendingLabel, "No", IsGood: true);

    internal static InfoRow BuildIntuneSyncRow(DateTimeOffset? lastSync, DateTimeOffset now) =>
        new(IntuneLastSyncLabel, lastSync?.ToLocalTime().ToString("g") ?? "Unknown",
            lastSync < now.AddDays(-14)
                ? new HealthIssue(
                    "intune-sync",
                    $"This computer last checked in with your company {(int)(now - lastSync.Value).TotalDays} days ago.",
                    "Connect to the internet, open the settings page, select your work account, then Info and Sync.",
                    SettingsText: "Open work account settings", SettingsUrl: "ms-settings:workplace")
                : null,
            IsGood: lastSync >= now.AddDays(-14));

    private static IEnumerable<InfoRow> BuildIntuneRows()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var enrollments = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Enrollments");
            string? enrollmentId = null;
            foreach (var name in enrollments?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                // Windows keeps other enrollment records here on every device; only this one is Intune.
                using var sub = enrollments!.OpenSubKey(name);
                if (sub?.GetValue("ProviderID") is "MS DM Server" && sub.GetValue("EnrollmentState") is 1)
                {
                    enrollmentId = name;
                    break;
                }
            }

            if (enrollmentId is null)
            {
                return new[] { new InfoRow(IntuneEnrolledLabel, "No") };
            }

            using var connection = baseKey.OpenSubKey(
                $@"SOFTWARE\Microsoft\Provisioning\OMADM\Accounts\{enrollmentId}\Protected\ConnInfo");
            return new[]
            {
                new InfoRow(IntuneEnrolledLabel, "Yes", IsGood: true),
                BuildIntuneSyncRow(ParseSyncTime(connection?.GetValue("ServerLastSuccessTime") as string), DateTimeOffset.UtcNow)
            };
        }
        catch
        {
            return new[] { new InfoRow(IntuneEnrolledLabel, "Unknown") };
        }
    }

    /// <summary>Parses the compact UTC format used by the Windows device management client.</summary>
    internal static DateTimeOffset? ParseSyncTime(string? value) =>
        DateTimeOffset.TryParseExact(value, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;

    private static string FormatUptime(TimeSpan uptime)
    {
        if (uptime.TotalDays >= 1)
        {
            return $"{(int)uptime.TotalDays}d {uptime.Hours}h";
        }

        if (uptime.TotalHours >= 1)
        {
            return $"{(int)uptime.TotalHours}h {uptime.Minutes}m";
        }

        return $"{(int)uptime.TotalMinutes}m";
    }
}
