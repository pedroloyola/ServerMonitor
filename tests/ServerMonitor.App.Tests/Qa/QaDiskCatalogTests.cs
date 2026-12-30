using ServerMonitor.App.Qa;
using ServerMonitor.Core.Models;

namespace ServerMonitor.App.Tests.Qa;

/// <summary>
/// SVA-71: the Debug-only QA catalogue has every agreed disk case, so each can be opened and seen. It sits under
/// Qa/ because the harness is not compiled outside Debug. Synthetic data only.
/// </summary>
public sealed class QaDiskCatalogTests
{
    [Fact]
    public void The_qa_detail_scenario_has_every_disk_case()
    {
        var snapshots = QaOverviewCatalog.Build("detail").Servers.Select(entry => entry.Snapshot).OfType<ServerMetricsSnapshot>().ToList();
        var lists = snapshots.Select(snapshot => snapshot.Disks).OfType<IReadOnlyList<ServerDiskUsage>>().ToList();

        Assert.Contains(snapshots, snapshot => snapshot is { Disks: null, DiskUsagePercent: not null });
        Assert.Contains(lists, disks => disks.Count == 1);
        Assert.Contains(lists, disks => disks.Count is > 2 and < 10);
        Assert.Contains(lists, disks => disks.Count == 32);
        Assert.Contains(lists, disks => disks.Any(disk => disk.IsHeld));
        Assert.Contains(lists, disks => disks.Any(disk => disk.Path.Length > 60));
        Assert.All(lists, disks => Assert.Equal(disks.Count, disks.Select(disk => disk.Path).Distinct().Count()));
    }
}
