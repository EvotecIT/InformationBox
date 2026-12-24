using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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

    public const string IntuneEnrolledLabel = "Intune enrolled";
    public const string IntuneLastSyncLabel = "Intune last sync";

    /// <summary>
    /// Builds placeholder rows while a background refresh is running.
    /// </summary>
    public static IReadOnlyList<InfoRow> BuildPlaceholder(TenantContext? tenant, HealthOptions? options = null)
    {
        const string checking = "Checking...";

        var rows = new List<InfoRow>
        {
            new(ConnectionLabel, checking),
            new(VpnLabel, checking),
            new(UptimeLabel, checking)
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
                rows.Add(new InfoRow(name, checking));
            }
        }

        rows.Add(new InfoRow(DiskSpaceLabel, checking));
        rows.Add(new InfoRow(WindowsUpdateLabel, checking));
        rows.Add(new InfoRow(RestartPendingLabel, checking));
        rows.Add(new InfoRow(IntuneEnrolledLabel, checking));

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

        var rows = new List<InfoRow>
        {
            new(ConnectionLabel, connectionType),
            new(VpnLabel, network.IsVpn ? "Connected" : "Not connected"),
            new(UptimeLabel, FormatUptime(TimeSpan.FromMilliseconds(Environment.TickCount64)))
        };

        rows.AddRange(await BuildPingRowsAsync(options, pingAsync, cancellationToken).ConfigureAwait(false));
        rows.Add(BuildDiskRow(systemDirectory, driveInfoFactory));
        rows.Add(BuildWindowsUpdateRow(readWindowsUpdateLastSuccessTime));
        rows.Add(BuildRestartRow());
        rows.AddRange(BuildIntuneRows());

        return WithJoinState(rows.AsReadOnly(), tenant);
    }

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

            rows.Add(new InfoRow(name, ms.HasValue ? $"OK ({ms.Value} ms)" : "Unreachable"));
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
            var pct = di.TotalSize > 0 ? (di.TotalFreeSpace * 100.0 / di.TotalSize) : 0;
            var state = pct < 10 ? "Low space" : "OK";
            return new InfoRow(DiskSpaceLabel, $"{state} ({pct:0}% free)");
        }
        catch
        {
            return new InfoRow(DiskSpaceLabel, "Unknown");
        }
    }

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
            return new InfoRow(RestartPendingLabel, update is null && servicing is null ? "No" : "Yes, restart to finish updates");
        }
        catch
        {
            return new InfoRow(RestartPendingLabel, "Unknown");
        }
    }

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
                new InfoRow(IntuneEnrolledLabel, "Yes"),
                new InfoRow(IntuneLastSyncLabel,
                    ParseSyncTime(connection?.GetValue("ServerLastSuccessTime") as string)?.ToLocalTime().ToString("g") ?? "Unknown")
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
