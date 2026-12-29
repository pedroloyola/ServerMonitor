using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Monitoring;

namespace ServerMonitor.Core.Tests.Monitoring;

/// <summary>
/// SVA-71 PR 2: one effective disk state per server. A complete list is the truth, a partial or missing one holds the
/// disks read before for at most an hour, and the system disk is always this reading's own.
/// </summary>
public sealed class EffectiveDiskTrackerTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    internal static ServerDiskUsage Disk(string path, double percent, bool system = false) =>
        new(path, 1000, (long)(percent * 10), percent, system);

    internal static ServerMetricsSnapshot Reading(
        DiskListStatus status,
        double root = 40,
        double? cpu = 10,
        params ServerDiskUsage[] others)
    {
        IReadOnlyList<ServerDiskUsage>? disks = status is DiskListStatus.Complete or DiskListStatus.Partial
            ? [Disk("/", root, system: true), .. others]
            : null;
        return new ServerMetricsSnapshot
        {
            ServerId = Guid.Empty,
            CollectedAt = Start,
            CpuUsagePercent = cpu,
            MemoryUsagePercent = 20,
            DiskTotalBytes = 1000,
            DiskUsedBytes = (long)(root * 10),
            DiskUsagePercent = root,
            Disks = disks,
            DiskListStatus = status
        };
    }

    [Fact]
    public void A_server_that_never_gave_a_list_keeps_no_list()
    {
        var tracker = new EffectiveDiskTracker();

        foreach (var status in new[] { DiskListStatus.NotRead, DiskListStatus.TimedOut, DiskListStatus.Failed, DiskListStatus.Skipped, DiskListStatus.Paused })
        {
            var reading = Reading(status);
            var update = tracker.Apply(reading, Start);

            Assert.Same(reading, update.Snapshot);
            Assert.Null(update.Snapshot.Disks);
            Assert.Empty(update.Removed);
        }
    }

    [Fact]
    public void A_complete_list_is_the_effective_list()
    {
        var tracker = new EffectiveDiskTracker();

        var update = tracker.Apply(Reading(DiskListStatus.Complete, others: Disk("/data", 70)), Start);

        Assert.Equal(["/", "/data"], update.Snapshot.Disks!.Select(d => d.Path));
        Assert.All(update.Snapshot.Disks!, d => Assert.False(d.IsHeld));
        Assert.Empty(update.Removed);
    }

    [Theory]
    [InlineData(DiskListStatus.TimedOut)]
    [InlineData(DiskListStatus.Failed)]
    [InlineData(DiskListStatus.Skipped)]
    [InlineData(DiskListStatus.Paused)]
    [InlineData(DiskListStatus.Partial)]
    public void A_missing_disk_is_held_with_its_last_values_and_the_root_is_fresh(DiskListStatus status)
    {
        var tracker = new EffectiveDiskTracker();
        tracker.Apply(Reading(DiskListStatus.Complete, root: 40, others: Disk("/data", 92)), Start);

        var update = tracker.Apply(Reading(status, root: 55), Start.AddMinutes(1));

        var disks = update.Snapshot.Disks!;
        Assert.Equal(["/", "/data"], disks.Select(d => d.Path));
        Assert.Equal(55, disks[0].UsagePercent);
        Assert.False(disks[0].IsHeld);
        Assert.True(disks[0].IsSystemDisk);
        Assert.Equal(92, disks[1].UsagePercent);
        Assert.True(disks[1].IsHeld);
        Assert.Empty(update.Removed);
    }

    [Fact]
    public void A_complete_list_without_a_disk_removes_it_now()
    {
        var tracker = new EffectiveDiskTracker();
        tracker.Apply(Reading(DiskListStatus.Complete, others: [Disk("/data", 92), Disk("/media", 30)]), Start);

        var update = tracker.Apply(Reading(DiskListStatus.Complete, others: Disk("/media", 31)), Start.AddMinutes(1));

        Assert.Equal(["/", "/media"], update.Snapshot.Disks!.Select(d => d.Path));
        var removed = Assert.Single(update.Removed);
        Assert.Equal("/data", removed.Path);
        Assert.Equal(92, removed.UsagePercent);
    }

    [Fact]
    public void A_held_disk_goes_after_one_hour_without_a_fresh_reading()
    {
        var tracker = new EffectiveDiskTracker();
        tracker.Apply(Reading(DiskListStatus.Complete, others: Disk("/data", 92)), Start);

        var before = tracker.Apply(Reading(DiskListStatus.Partial), Start + EffectiveDiskTracker.MaximumHold - TimeSpan.FromSeconds(1));
        var after = tracker.Apply(Reading(DiskListStatus.Partial), Start + EffectiveDiskTracker.MaximumHold);

        Assert.Contains(before.Snapshot.Disks!, d => d.Path == "/data" && d.IsHeld);
        Assert.Empty(before.Removed);
        Assert.Equal(["/"], after.Snapshot.Disks!.Select(d => d.Path));
        Assert.Equal("/data", Assert.Single(after.Removed).Path);
    }

    [Fact]
    public void A_fresh_reading_restarts_the_hour()
    {
        var tracker = new EffectiveDiskTracker();
        tracker.Apply(Reading(DiskListStatus.Complete, others: Disk("/data", 50)), Start);
        tracker.Apply(Reading(DiskListStatus.Partial, others: Disk("/data", 60)), Start.AddMinutes(50));

        var update = tracker.Apply(Reading(DiskListStatus.TimedOut), Start.AddMinutes(100));

        var held = Assert.Single(update.Snapshot.Disks!, d => d.Path == "/data");
        Assert.True(held.IsHeld);
        Assert.Equal(60, held.UsagePercent);
    }

    [Fact]
    public void Once_a_list_was_given_a_missing_list_keeps_the_system_disk_from_the_root_reading()
    {
        var tracker = new EffectiveDiskTracker();
        tracker.Apply(Reading(DiskListStatus.Complete, root: 40), Start);

        var update = tracker.Apply(Reading(DiskListStatus.TimedOut, root: 41), Start.AddMinutes(1));

        var system = Assert.Single(update.Snapshot.Disks!);
        Assert.Equal("/", system.Path);
        Assert.True(system.IsSystemDisk);
        Assert.False(system.IsHeld);
        Assert.Equal(41, system.UsagePercent);
    }

    [Fact]
    public void The_effective_list_keeps_the_cap_with_the_fullest_disks()
    {
        var tracker = new EffectiveDiskTracker();
        var first = Enumerable.Range(0, 31).Select(i => Disk($"/a{i:D2}", 10 + i)).ToArray();
        tracker.Apply(Reading(DiskListStatus.Complete, others: first), Start);
        var second = Enumerable.Range(0, 5).Select(i => Disk($"/b{i}", 90 + i)).ToArray();

        var update = tracker.Apply(Reading(DiskListStatus.Partial, others: second), Start.AddMinutes(1));

        var disks = update.Snapshot.Disks!;
        Assert.Equal(EffectiveDiskTracker.MaximumDisks, disks.Count);
        Assert.Equal("/", disks[0].Path);
        Assert.All(second, fresh => Assert.Contains(disks, d => d.Path == fresh.Path && !d.IsHeld));
        Assert.DoesNotContain(disks, d => d.Path == "/a00");
    }

    [Fact]
    public void Two_disks_with_the_same_displayed_path_count_once_as_the_fullest()
    {
        // Distinct mounts can clean or shorten to the same text; the fuller one must never be the one that is lost.
        var tracker = new EffectiveDiskTracker();

        var update = tracker.Apply(
            Reading(DiskListStatus.Complete, others: [Disk("/srv/…/data", 95), Disk("/srv/…/data", 20)]),
            Start);
        var reversed = new EffectiveDiskTracker().Apply(
            Reading(DiskListStatus.Complete, others: [Disk("/srv/…/data", 20), Disk("/srv/…/data", 95)]),
            Start);

        Assert.Equal(95, Assert.Single(update.Snapshot.Disks!, d => d.Path == "/srv/…/data").UsagePercent);
        Assert.Equal(95, Assert.Single(reversed.Snapshot.Disks!, d => d.Path == "/srv/…/data").UsagePercent);
        Assert.Empty(update.Removed);
    }

    [Fact]
    public void A_held_duplicate_keeps_the_fullest_value()
    {
        var tracker = new EffectiveDiskTracker();
        tracker.Apply(Reading(DiskListStatus.Complete, others: [Disk("/srv/…/data", 20), Disk("/srv/…/data", 95)]), Start);

        var update = tracker.Apply(Reading(DiskListStatus.TimedOut), Start.AddMinutes(1));

        var held = Assert.Single(update.Snapshot.Disks!, d => d.Path == "/srv/…/data");
        Assert.True(held.IsHeld);
        Assert.Equal(95, held.UsagePercent);
    }

    [Fact]
    public void New_paths_at_every_partial_reading_stay_within_the_cap_and_the_dropped_ones_are_removed()
    {
        var tracker = new EffectiveDiskTracker();
        var removed = new List<ServerDiskUsage>();
        const int readings = 40;
        const int perReading = 5;

        for (var reading = 0; reading < readings; reading++)
        {
            var disks = Enumerable.Range(0, perReading).Select(i => Disk($"/r{reading:D2}/d{i}", 50)).ToArray();
            var update = tracker.Apply(Reading(DiskListStatus.Partial, others: disks), Start.AddSeconds(30 * reading));
            removed.AddRange(update.Removed);

            // Every disk read now is in the effective list, fresh.
            Assert.All(disks, d => Assert.Contains(update.Snapshot.Disks!, e => e.Path == d.Path && !e.IsHeld));
        }

        // 200 paths seen in 20 minutes (none expired): the newest 64 are kept, the other 136 removed, oldest first.
        var seen = Enumerable.Range(0, readings)
            .SelectMany(reading => Enumerable.Range(0, perReading).Select(i => $"/r{reading:D2}/d{i}"))
            .ToList();
        Assert.Equal(seen.Take(seen.Count - EffectiveDiskTracker.MaximumHeldDisks), removed.Select(d => d.Path));

        // The disks left are the newest ones: a missing list now holds exactly the cap's worth.
        var last = tracker.Apply(Reading(DiskListStatus.TimedOut), Start.AddSeconds(30 * readings));
        Assert.Empty(last.Removed);
        Assert.All(last.Snapshot.Disks!.Where(d => !d.IsSystemDisk), d => Assert.True(d.IsHeld));
    }

    [Fact]
    public void The_cap_never_drops_a_disk_read_in_this_collection()
    {
        var tracker = new EffectiveDiskTracker();
        var old = Enumerable.Range(0, EffectiveDiskTracker.MaximumHeldDisks).Select(i => Disk($"/old{i:D2}", 99)).ToArray();
        tracker.Apply(Reading(DiskListStatus.Partial, others: old[..32]), Start);
        tracker.Apply(Reading(DiskListStatus.Partial, others: old[32..]), Start.AddMinutes(1));

        var fresh = Enumerable.Range(0, 3).Select(i => Disk($"/new{i}", 100)).ToArray();
        var update = tracker.Apply(Reading(DiskListStatus.Partial, others: fresh), Start.AddMinutes(2));

        Assert.Equal(["/old00", "/old01", "/old02"], update.Removed.Select(d => d.Path));
        Assert.All(update.Removed, d => Assert.Equal(99, d.UsagePercent));
        Assert.All(fresh, d => Assert.Contains(update.Snapshot.Disks!, e => e.Path == d.Path && !e.IsHeld));
    }

    [Fact]
    public void Reset_forgets_everything()
    {
        var tracker = new EffectiveDiskTracker();
        tracker.Apply(Reading(DiskListStatus.Complete, others: Disk("/data", 92)), Start);

        tracker.Reset();
        var update = tracker.Apply(Reading(DiskListStatus.TimedOut), Start.AddMinutes(1));

        Assert.Null(update.Snapshot.Disks);
        Assert.Empty(update.Removed);
    }
}
