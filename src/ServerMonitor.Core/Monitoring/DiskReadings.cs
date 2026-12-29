using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;

namespace ServerMonitor.Core.Monitoring;

/// <summary>Which disk value health and history read (SVA-71).</summary>
public enum DiskHealthSource
{
    /// <summary>The system disk's own reading (<see cref="ServerMetricsSnapshot.DiskUsagePercent"/>), as before SVA-71.</summary>
    SystemDisk = 0,

    /// <summary>The fullest disk of the effective list, falling back to the system disk's reading without a list.</summary>
    FullestDisk
}

/// <summary>
/// The disk value of one snapshot for health and for the history line (SVA-71 PR 2). With
/// <see cref="DiskHealthSource.SystemDisk"/> both are exactly today's <see cref="ServerMetricsSnapshot.DiskUsagePercent"/>.
/// </summary>
public static class DiskReadings
{
    /// <summary>The disk percent health reads: held disks count, so a missing list never looks like a recovery.</summary>
    public static double? HealthPercent(ServerMetricsSnapshot? snapshot, DiskHealthSource source)
    {
        if (snapshot is null)
        {
            return null;
        }

        if (source == DiskHealthSource.SystemDisk || Fullest(snapshot.Disks) is not { } fullest)
        {
            return snapshot.DiskUsagePercent;
        }

        // The list's system disk is the same reading; the root value still counts if the list has no "/" row.
        return snapshot.DiskUsagePercent is { } root && root > fullest.UsagePercent ? root : fullest.UsagePercent;
    }

    /// <summary>
    /// The disk percent the history records. A value is never older than its sample (ADR-015): when the fullest disk
    /// is held from an earlier collection, the sample's disk is empty, a gap rather than a dip. A disk read in this
    /// collection, the system disk included, records as usual.
    /// </summary>
    public static double? HistoryPercent(ServerMetricsSnapshot? snapshot, DiskHealthSource source)
    {
        if (snapshot is null)
        {
            return null;
        }

        if (source == DiskHealthSource.SystemDisk || Fullest(snapshot.Disks) is not { } fullest)
        {
            return snapshot.DiskUsagePercent;
        }

        if (snapshot.DiskUsagePercent is { } root && root >= fullest.UsagePercent)
        {
            return root;
        }

        return fullest.IsHeld ? null : fullest.UsagePercent;
    }

    /// <summary>
    /// Whether a move to Healthy is only a disk leaving the state (SVA-71 PR 2): health, recomputed with the removed
    /// disks' last values added back, would still not be healthy. Only a recovery from Warning or Critical is ever
    /// silenced; an alert about a problem never is.
    /// </summary>
    public static bool IsSilentRecovery(
        ServerHealth previous,
        ServerHealth current,
        ServerMetricsSnapshot? snapshot,
        IReadOnlyList<ServerDiskUsage> removed,
        MonitoringThresholds? thresholds,
        DiskHealthSource source)
    {
        ArgumentNullException.ThrowIfNull(removed);
        if (snapshot is null
            || removed.Count == 0
            || current != ServerHealth.Healthy
            || previous is not (ServerHealth.Warning or ServerHealth.Critical))
        {
            return false;
        }

        var withRemoved = snapshot with { Disks = [.. snapshot.Disks ?? [], .. removed] };
        return HealthEvaluator.EvaluateFromMetrics(withRemoved, thresholds, source) != ServerHealth.Healthy;
    }

    // The fullest disk; a fresh one wins a tie with a held one.
    private static ServerDiskUsage? Fullest(IReadOnlyList<ServerDiskUsage>? disks) =>
        disks is null or { Count: 0 }
            ? null
            : disks
                .Where(static disk => double.IsFinite(disk.UsagePercent))
                .OrderByDescending(static disk => disk.UsagePercent)
                .ThenBy(static disk => disk.IsHeld)
                .FirstOrDefault();
}
