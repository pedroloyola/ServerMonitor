using ServerMonitor.Core.Models;

namespace ServerMonitor.Core.Monitoring;

/// <summary>
/// One server's disk state across collections (SVA-71 PR 2), in memory only. Each successful collection gives one
/// effective list, which then replaces the snapshot's <see cref="ServerMetricsSnapshot.Disks"/> for everything that
/// reads it (health, screens, widget, MCP):
/// <list type="bullet">
/// <item>the system disk (<c>/</c>) is always this collection's own reading, never held;</item>
/// <item>a <see cref="DiskListStatus.Complete"/> list is the truth: a disk missing from it is removed now;</item>
/// <item>any other list (partial or missing) keeps each disk read earlier, marked <see cref="ServerDiskUsage.IsHeld"/>,
/// for at most <see cref="MaximumHold"/> after its last fresh reading; then it is removed;</item>
/// <item>a server that never gave a list keeps <see cref="ServerMetricsSnapshot.Disks"/> null, as before.</item>
/// </list>
/// Not persisted: a restart starts from the next list.
/// </summary>
public sealed class EffectiveDiskTracker
{
    public static readonly TimeSpan MaximumHold = TimeSpan.FromHours(1);

    /// <summary>The same cap as the collection's list (<c>DiskListShaper.MaximumDisks</c>).</summary>
    public const int MaximumDisks = 32;

    private readonly object _sync = new();
    private readonly Dictionary<string, (ServerDiskUsage Disk, DateTimeOffset FreshAt)> _held = new(StringComparer.Ordinal);

    // Once a server gave a list, even one with only "/", its effective list stays a list (the system disk from the
    // root reading), so a missing list never turns it back to "not read".
    private bool _hasGivenList;

    /// <summary>Builds this collection's effective snapshot and says which disks left the state.</summary>
    public EffectiveDiskUpdate Apply(ServerMetricsSnapshot fresh, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(fresh);
        lock (_sync)
        {
            var removed = new List<ServerDiskUsage>();
            var freshOthers = fresh.Disks?
                .Where(static disk => !disk.IsSystemDisk)
                .Select(static disk => disk with { IsHeld = false })
                .ToList();
            var freshPaths = freshOthers?.Select(static disk => disk.Path).ToHashSet(StringComparer.Ordinal)
                             ?? new HashSet<string>(StringComparer.Ordinal);

            // Disks of the state this list does not cover: removed by a complete list, else held until they expire.
            foreach (var (path, (disk, freshAt)) in _held.ToList())
            {
                if (freshPaths.Contains(path))
                {
                    continue;
                }

                if (fresh.DiskListStatus == DiskListStatus.Complete || now - freshAt >= MaximumHold)
                {
                    _held.Remove(path);
                    removed.Add(disk);
                }
            }

            foreach (var disk in freshOthers ?? [])
            {
                _held[disk.Path] = (disk, now);
            }

            _hasGivenList |= fresh.Disks is not null;
            if (!_hasGivenList)
            {
                return new EffectiveDiskUpdate(fresh, removed);
            }

            var system = SystemDisk(fresh);
            var others = _held.Values
                .Select(entry => freshPaths.Contains(entry.Disk.Path) ? entry.Disk : entry.Disk with { IsHeld = true })
                .ToList();
            var effective = Order(system, others);
            return new EffectiveDiskUpdate(fresh with { Disks = effective.Count == 0 ? null : effective }, removed);
        }
    }

    /// <summary>Forgets everything, as after a restart (another host, or the server removed).</summary>
    public void Reset()
    {
        lock (_sync)
        {
            _held.Clear();
            _hasGivenList = false;
        }
    }

    private static ServerDiskUsage? SystemDisk(ServerMetricsSnapshot fresh)
    {
        if (fresh.Disks?.FirstOrDefault(static disk => disk.IsSystemDisk) is { } listed)
        {
            return listed with { IsHeld = false };
        }

        return fresh is { DiskTotalBytes: { } total, DiskUsedBytes: { } used, DiskUsagePercent: { } percent }
               && total > 0
               && used >= 0
               && used <= total
               && double.IsFinite(percent)
               && percent is >= 0 and <= 100
            ? new ServerDiskUsage("/", total, used, percent, IsSystemDisk: true)
            : null;
    }

    // The system disk first, then by path; over the cap, the fullest others are kept, as the collection does.
    private static List<ServerDiskUsage> Order(ServerDiskUsage? system, IEnumerable<ServerDiskUsage> others)
    {
        var room = system is null ? MaximumDisks : MaximumDisks - 1;
        var kept = others
            .OrderByDescending(static disk => disk.UsagePercent)
            .ThenBy(static disk => disk.IsHeld)
            .ThenBy(static disk => disk.Path, StringComparer.Ordinal)
            .Take(room)
            .OrderBy(static disk => disk.Path, StringComparer.Ordinal);
        var result = new List<ServerDiskUsage>(MaximumDisks);
        if (system is not null)
        {
            result.Add(system);
        }

        result.AddRange(kept);
        return result;
    }
}

/// <summary>One collection's effective snapshot, and the disks it removed from the state with their last values.</summary>
public sealed record EffectiveDiskUpdate(ServerMetricsSnapshot Snapshot, IReadOnlyList<ServerDiskUsage> Removed);
