using ServerMonitor.Collectors.Disks;
using ServerMonitor.Collectors.Linux.Parsing;
using ServerMonitor.Collectors.MacOS.Parsing;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Interfaces;
using ServerMonitor.Core.Models;
using ServerMonitor.Infrastructure.Collectors.MacOS;

namespace ServerMonitor.Collectors.MacOS;

/// <summary>
/// Collects metrics from a macOS server over the fixed commands exposed by
/// IMacOsMetricsRemoteSource, normalizing them into the same
/// <see cref="ServerMetricsSnapshot"/> used by Linux. Rejects any non-macOS
/// server up front, without issuing a remote call. The hostname is parsed with
/// the shared, OS-agnostic <see cref="HostnameParser"/>.
/// </summary>
public sealed class MacOsMetricsCollector : IServerMetricsCollector
{
    private readonly IMacOsMetricsRemoteSource _remoteSource;
    private readonly TimeProvider _timeProvider;
    private readonly MacOsMetricsCollectorOptions _options;

    public MacOsMetricsCollector(
        IMacOsMetricsRemoteSource remoteSource,
        TimeProvider? timeProvider = null,
        MacOsMetricsCollectorOptions? options = null)
    {
        _remoteSource = remoteSource ?? throw new ArgumentNullException(nameof(remoteSource));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _options = options ?? MacOsMetricsCollectorOptions.Default;
    }

    public Task<ServerMetricsCollectionResult> CollectAsync(
        Server server,
        CancellationToken cancellationToken = default) =>
        CollectCoreAsync(server, null, cancellationToken);

    public Task<ServerMetricsCollectionResult> CollectAsync(
        Server server,
        MetricsCollectionPhases phases,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(phases);
        return CollectCoreAsync(server, phases, cancellationToken);
    }

    private async Task<ServerMetricsCollectionResult> CollectCoreAsync(
        Server server,
        MetricsCollectionPhases? phases,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);

        if (server.OperatingSystem != ServerOperatingSystem.MacOS)
        {
            return ServerMetricsCollectionResult.Failure(MetricsCollectionErrorCode.UnsupportedOperatingSystem);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return ServerMetricsCollectionResult.Failure(MetricsCollectionErrorCode.Cancelled);
        }

        try
        {
            if (phases is null)
            {
                var remoteResult = await _remoteSource
                    .CollectAsync(server, _options.Timeout, cancellationToken)
                    .ConfigureAwait(false);
                return Map(server, remoteResult);
            }

            // Phase 1 is mapped and handed on from the session's callback; the returned result then only means the
            // session (and its probes) is over, so it is returned without being mapped or published again.
            ServerMetricsCollectionResult? published = null;
            var finalResult = await _remoteSource
                .CollectAsync(
                    server,
                    _options.Timeout,
                    baseResult =>
                    {
                        published = Map(server, baseResult);
                        phases.OnBaseResult(published);
                    },
                    phases.Probes,
                    cancellationToken)
                .ConfigureAwait(false);
            return published ?? Map(server, finalResult);
        }
        catch (OperationCanceledException)
        {
            return ServerMetricsCollectionResult.Failure(MetricsCollectionErrorCode.Cancelled);
        }
        catch (Exception)
        {
            // The remote source and parsers are not expected to throw, but a
            // collector must never crash its caller over a single server.
            return ServerMetricsCollectionResult.Failure(MetricsCollectionErrorCode.Unexpected);
        }
    }

    private ServerMetricsCollectionResult Map(Server server, MacOsMetricsRemoteResult remoteResult)
    {
        if (!remoteResult.ConnectionResult.IsSuccess)
        {
            return ServerMetricsCollectionResult.Failure(
                MapConnectionError(remoteResult.ConnectionResult.ErrorCode),
                remoteResult.ConnectionResult);
        }

        if (remoteResult.Data is not { } data)
        {
            return ServerMetricsCollectionResult.Failure(
                MetricsCollectionErrorCode.NoMetricsAvailable,
                remoteResult.ConnectionResult);
        }

        var snapshot = BuildSnapshot(server.Id, data);
        if (!snapshot.HasAnyData)
        {
            return ServerMetricsCollectionResult.Failure(
                MetricsCollectionErrorCode.NoMetricsAvailable,
                remoteResult.ConnectionResult);
        }

        return ServerMetricsCollectionResult.Success(snapshot, remoteResult.ConnectionResult);
    }

    private ServerMetricsSnapshot BuildSnapshot(Guid serverId, MacOsMetricsRawData data)
    {
        var memory = MacMemoryParser.Parse(data.VmStat, data.PhysicalMemory);
        var disk = MacDiskUsageParser.Parse(data.RootFileSystem);
        var os = SwVersParser.Parse(data.SwVers);
        var load = MacLoadAverageParser.Parse(data.LoadAverage);
        var disks = DiskListShaper.Read(
            MacDiskListParser.ParseList(data.DiskList, data.MountList),
            data.DiskListStatus,
            disk.TotalBytes,
            disk.UsedBytes,
            disk.UsagePercent);

        return new ServerMetricsSnapshot
        {
            ServerId = serverId,
            CollectedAt = _timeProvider.GetUtcNow(),
            CpuUsagePercent = MacCpuParser.CalculateUsagePercent(data.CpuTop),
            MemoryUsedBytes = memory.UsedBytes,
            MemoryTotalBytes = memory.TotalBytes,
            MemoryUsagePercent = memory.UsagePercent,
            DiskUsedBytes = disk.UsedBytes,
            DiskTotalBytes = disk.TotalBytes,
            DiskUsagePercent = disk.UsagePercent,
            Disks = disks.Disks,
            DiskListStatus = disks.Status,
            Uptime = ComputeUptime(data.BootTime),
            Hostname = HostnameParser.Parse(data.Hostname),
            OperatingSystemName = os.ProductName,
            OperatingSystemVersion = os.ProductVersion,
            LoadAverage1 = load.Load?.OneMinute,
            LoadAverage5 = load.Load?.FiveMinutes,
            LoadAverage15 = load.Load?.FifteenMinutes,
            LogicalCpuCount = load.LogicalCpuCount
        };
    }

    private TimeSpan? ComputeUptime(string? bootTimeOutput)
    {
        if (BootTimeParser.Parse(bootTimeOutput) is not { } bootTime)
        {
            return null;
        }

        var uptime = _timeProvider.GetUtcNow() - bootTime;
        return uptime < TimeSpan.Zero ? null : uptime;
    }

    private static MetricsCollectionErrorCode MapConnectionError(SshConnectionErrorCode errorCode) => errorCode switch
    {
        SshConnectionErrorCode.InvalidConfiguration => MetricsCollectionErrorCode.InvalidConfiguration,
        SshConnectionErrorCode.Cancelled => MetricsCollectionErrorCode.Cancelled,
        SshConnectionErrorCode.ConnectionTimedOut => MetricsCollectionErrorCode.TimedOut,
        _ => MetricsCollectionErrorCode.ConnectionFailed
    };
}
