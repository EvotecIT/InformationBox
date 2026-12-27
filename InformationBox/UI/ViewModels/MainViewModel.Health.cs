using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InformationBox.Services;

namespace InformationBox.UI.ViewModels;

/// <summary>
/// Runs the health checks in the background and summarizes them.
/// </summary>
public sealed partial class MainViewModel
{
    private CancellationTokenSource? _healthRefreshCancellation;
    private Task? _healthRefreshTask;
    private int _healthRefreshSequence;
    private IReadOnlyList<InfoRow>? _healthRowsCache;
    private DateTimeOffset? _healthRowsCacheAtUtc;
    private HealthNetworkCacheKey? _healthRowsCacheNetworkKey;

    private readonly record struct HealthNetworkCacheKey(
        string ConnectionType,
        string? AdapterName,
        string? Ipv4Address,
        bool IsVpn);

    /// <summary>
    /// Schedules a background refresh of <see cref="HealthRows"/>.
    /// </summary>
    /// <remarks>
    /// Uses a monotonic sequence number (<see cref="_healthRefreshSequence"/>) so that when multiple refreshes are triggered
    /// (e.g., rapid clicks), only the latest result is applied to the UI and earlier work is ignored.
    /// </remarks>
    private void ScheduleHealthRefresh(bool force = false)
    {
        var now = DateTimeOffset.UtcNow;
        var networkKey = GetHealthNetworkCacheKey(NetworkStatus);
        var cacheDurationSeconds = Math.Max(0, Config.Health.CacheSeconds);
        var cacheDuration = TimeSpan.FromSeconds(cacheDurationSeconds);
        var canUseCache = cacheDuration > TimeSpan.Zero;

        if (!force &&
            canUseCache &&
            _healthRowsCache != null &&
            _healthRowsCacheAtUtc.HasValue &&
            now - _healthRowsCacheAtUtc.Value < cacheDuration &&
            _healthRowsCacheNetworkKey.HasValue &&
            _healthRowsCacheNetworkKey.Value.Equals(networkKey))
        {
            RunOnUiThread(() =>
            {
                SetHealthRows(HealthCheckBuilder.WithJoinState(_healthRowsCache, _currentTenant));
            });
            return;
        }

        if (!force && _healthRefreshTask is { IsCompleted: false })
        {
            RunOnUiThread(() =>
            {
                SetHealthRows(HealthCheckBuilder.WithJoinState(HealthRows, _currentTenant));
            });
            return;
        }

        RunOnUiThread(() =>
        {
            SetHealthRows(HealthCheckBuilder.BuildPlaceholder(_currentTenant, Config.Health));
        });

        if (_disposed)
        {
            return;
        }

        _healthRefreshCancellation?.Cancel();
        _healthRefreshCancellation?.Dispose();
        _healthRefreshCancellation = new CancellationTokenSource();

        var cancellationToken = _healthRefreshCancellation.Token;
        var refreshId = Interlocked.Increment(ref _healthRefreshSequence);
        var tenantSnapshot = _currentTenant;
        var networkSnapshot = NetworkStatus;
        var systemDirectory = Environment.SystemDirectory;
        var cacheKeySnapshot = networkKey;
        var healthOptions = Config.Health;

        _healthRefreshTask = Task.Run(async () =>
        {
            IReadOnlyList<InfoRow>? rows;
            var completed = true;
            try
            {
                rows = await HealthCheckBuilder.BuildAsync(
                        networkSnapshot,
                        tenantSnapshot,
                        systemDirectory,
                        healthOptions,
                        pingAsync: null,
                        driveInfoFactory: null,
                        readWindowsUpdateLastSuccessTime: null,
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Logger.Error("Health checks failed", ex);
                completed = false;
                rows = HealthCheckBuilder.BuildPlaceholder(tenantSnapshot, healthOptions)
                    .Select(r => r with { Value = "Unknown" })
                    .ToList()
                    .AsReadOnly();
            }

            var builtAt = DateTimeOffset.UtcNow;
            RunOnUiThread(() =>
            {
                if (_disposed || cancellationToken.IsCancellationRequested || refreshId != _healthRefreshSequence)
                {
                    return;
                }

                _healthRowsCache = rows;
                _healthRowsCacheAtUtc = builtAt;
                _healthRowsCacheNetworkKey = cacheKeySnapshot;

                SetHealthRows(HealthCheckBuilder.WithJoinState(rows, _currentTenant));
                ApplyIssues(rows, completed);
            });
        });
    }

    private static HealthNetworkCacheKey GetHealthNetworkCacheKey(NetworkStatus network)
        => new(network.ConnectionType ?? string.Empty, network.AdapterName, network.Ipv4Address, network.IsVpn);

    private void SetHealthRows(IReadOnlyList<InfoRow> rows)
    {
        HealthRows = rows;
        OnPropertyChanged(nameof(HealthRows));
        OnPropertyChanged(nameof(HealthSummary));
    }
}
