using ServerMonitor.Core.Models;
using ServerMonitor.Core.Probes;

namespace ServerMonitor.Infrastructure.Collectors.MacOS;

/// <summary>
/// Provides the fixed macOS data sources needed by the metrics collector.
/// Mirrors <c>ILinuxMetricsRemoteSource</c>: it intentionally exposes no
/// arbitrary remote-command API. The macOS CPU sample is produced by a single
/// self-sampling command (top -l 2), so there is no external sample interval.
/// </summary>
public interface IMacOsMetricsRemoteSource
{
    Task<MacOsMetricsRemoteResult> CollectAsync(
        Server server,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Two-phase collection in ONE session, as in <c>ILinuxMetricsRemoteSource</c>: <paramref name="onBaseResult"/>
    /// receives the built-in result as soon as it is ready, only when it succeeded; then the due probes run before
    /// the session closes. When <paramref name="onBaseResult"/> was called, the returned result must not be published
    /// again. This default runs no probes and calls back after the session closed.
    /// </summary>
    async Task<MacOsMetricsRemoteResult> CollectAsync(
        Server server,
        TimeSpan timeout,
        Action<MacOsMetricsRemoteResult> onBaseResult,
        RemoteProbeReservation? probes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onBaseResult);
        var result = await CollectAsync(server, timeout, cancellationToken).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            RemoteResultCallback.Invoke(onBaseResult, result);
        }

        return result;
    }
}

public sealed record MacOsMetricsRemoteResult
{
    public required SshConnectionResult ConnectionResult { get; init; }

    public MacOsMetricsRawData? Data { get; init; }

    public bool IsSuccess => ConnectionResult.IsSuccess && Data is { HasAnySource: true };
}

public sealed record MacOsMetricsRawData
{
    /// <summary>At least one source answered. Without any, the collection counts as failed.</summary>
    public bool HasAnySource =>
        CpuTop is not null
        || VmStat is not null
        || PhysicalMemory is not null
        || RootFileSystem is not null
        || BootTime is not null
        || Hostname is not null
        || SwVers is not null
        || LoadAverage is not null;

    public string? CpuTop { get; init; }

    public string? VmStat { get; init; }

    public string? PhysicalMemory { get; init; }

    public string? RootFileSystem { get; init; }

    public string? BootTime { get; init; }

    public string? Hostname { get; init; }

    public string? SwVers { get; init; }

    public string? LoadAverage { get; init; }

    /// <summary>
    /// SVA-71: the standard output of the disk list (<c>df -P -k -l</c>), when it and <see cref="MountList"/> both ran
    /// within their shared limit; df may exit 0 or 1, as on Linux. Null otherwise, and then <see cref="MountList"/> is
    /// null too. Not a source of its own: <see cref="HasAnySource"/> leaves it out.
    /// </summary>
    public string? DiskList { get; init; }

    /// <summary>SVA-71: the mount table (<c>mount</c>, exit 0 only), read for the read-only flag. Null with <see cref="DiskList"/>.</summary>
    public string? MountList { get; init; }

    /// <summary>SVA-71 PR 2: how the disk list ended (complete on exit 0, partial on exit 1, timed out, ...).</summary>
    public DiskListStatus DiskListStatus { get; init; }
}
