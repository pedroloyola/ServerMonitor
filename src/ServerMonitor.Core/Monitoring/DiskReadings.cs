using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;

namespace ServerMonitor.Core.Monitoring;

/// <summary>
/// The disk one snapshot stands for: its percent and the used and total bytes of that same disk. <see cref="Disk"/> is
/// the listed disk the values come from, or null when they are the system disk's own reading
/// (<see cref="ServerMetricsSnapshot.DiskUsagePercent"/> and its bytes).
/// </summary>
public sealed record DiskReading(double? UsagePercent, long? UsedBytes, long? TotalBytes, ServerDiskUsage? Disk);

/// <summary>
/// The disk value of one snapshot (SVA-71). <see cref="Effective"/> is the one reading every screen, the widget and
/// health use, so none of them reads the system disk's fields on its own: the fullest disk of the effective list, or
/// the system disk's own <see cref="ServerMetricsSnapshot.DiskUsagePercent"/> and bytes when there is no list.
/// </summary>
public static class DiskReadings
{
    /// <summary>
    /// The disk a snapshot shows and health reads: the fullest disk of the effective list, or the system disk's reading
    /// without a list. Held disks count, so a missing list never looks like a recovery. Null only without a snapshot.
    /// </summary>
    public static DiskReading? Effective(ServerMetricsSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return null;
        }

        var system = new DiskReading(snapshot.DiskUsagePercent, snapshot.DiskUsedBytes, snapshot.DiskTotalBytes, null);
        if (Fullest(snapshot.Disks) is not { } fullest)
        {
            return system;
        }

        // The list's system disk is the same reading; the root value still counts if the list has no "/" row.
        return snapshot.DiskUsagePercent is { } root && root > fullest.UsagePercent
            ? system
            : new DiskReading(fullest.UsagePercent, fullest.UsedBytes, fullest.TotalBytes, fullest);
    }

    /// <summary>The disk percent health reads: <see cref="Effective"/>'s percent.</summary>
    public static double? HealthPercent(ServerMetricsSnapshot? snapshot) =>
        Effective(snapshot)?.UsagePercent;

    /// <summary>
    /// The disk percent the history records. A value is never older than its sample (ADR-015): when the fullest disk
    /// is held from an earlier collection, the sample's disk is empty, a gap rather than a dip. A disk read in this
    /// collection, the system disk included, records as usual.
    /// </summary>
    public static double? HistoryPercent(ServerMetricsSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return null;
        }

        if (Fullest(snapshot.Disks) is not { } fullest)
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
        MonitoringThresholds? thresholds)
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
        return HealthEvaluator.EvaluateFromMetrics(withRemoved, thresholds) != ServerHealth.Healthy;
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
