using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Monitoring;
using static ServerMonitor.Core.Tests.Monitoring.EffectiveDiskTrackerTests;

namespace ServerMonitor.Core.Tests.Monitoring;

/// <summary>
/// SVA-71 PR 2: health, history and "back to normal" over the effective disk state, cycle by cycle, with the fullest
/// disk switched on (as PR 3 will). With the system disk (today's default) nothing changes.
/// </summary>
public sealed class DiskReadingsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>One cycle as the engine runs it: the store's tracker, then health, the silent flag and the history value.</summary>
    private sealed class Server(DiskHealthSource source = DiskHealthSource.FullestDisk)
    {
        private readonly EffectiveDiskTracker _tracker = new();

        public ServerHealth Health { get; private set; } = ServerHealth.Unknown;

        public (ServerHealth Health, bool Silent, double? History) Cycle(ServerMetricsSnapshot reading, DateTimeOffset now)
        {
            var update = _tracker.Apply(reading, now);
            var health = HealthEvaluator.EvaluateFromMetrics(update.Snapshot, MonitoringThresholds.Default, source);
            var silent = DiskReadings.IsSilentRecovery(Health, health, update.Snapshot, update.Removed, MonitoringThresholds.Default, source);
            Health = health;
            return (health, silent, DiskReadings.HistoryPercent(update.Snapshot, source));
        }
    }

    [Fact]
    public void The_system_disk_source_reads_only_the_root_as_today()
    {
        var snapshot = Reading(DiskListStatus.Complete, root: 40, others: Disk("/data", 95));

        Assert.Equal(40, DiskReadings.HealthPercent(snapshot, DiskHealthSource.SystemDisk));
        Assert.Equal(40, DiskReadings.HistoryPercent(snapshot, DiskHealthSource.SystemDisk));
        Assert.Equal(ServerHealth.Healthy, HealthEvaluator.EvaluateFromMetrics(snapshot, MonitoringThresholds.Default, DiskHealthSource.SystemDisk));
        Assert.Equal(ServerHealth.Healthy, HealthEvaluator.EvaluateFromMetrics(snapshot, MonitoringThresholds.Default));
    }

    [Fact]
    public void The_fullest_disk_source_reads_the_fullest_disk()
    {
        var snapshot = Reading(DiskListStatus.Complete, root: 40, others: Disk("/data", 95));

        Assert.Equal(95, DiskReadings.HealthPercent(snapshot, DiskHealthSource.FullestDisk));
        Assert.Equal(ServerHealth.Critical, HealthEvaluator.EvaluateFromMetrics(snapshot, MonitoringThresholds.Default, DiskHealthSource.FullestDisk));
    }

    [Fact]
    public void Without_a_list_the_fullest_disk_source_reads_the_root()
    {
        var snapshot = Reading(DiskListStatus.TimedOut, root: 85);

        Assert.Equal(85, DiskReadings.HealthPercent(snapshot, DiskHealthSource.FullestDisk));
        Assert.Equal(85, DiskReadings.HistoryPercent(snapshot, DiskHealthSource.FullestDisk));
    }

    [Fact]
    public void The_system_disk_reading_is_the_snapshot_own_disk_fields_even_with_a_fuller_disk_listed()
    {
        var snapshot = Reading(DiskListStatus.Complete, root: 40, others: new ServerDiskUsage("/data", 4000, 3800, 95, false));

        Assert.Equal(new DiskReading(40, 400, 1000, null), DiskReadings.Effective(snapshot, DiskHealthSource.SystemDisk));
    }

    [Fact]
    public void The_system_disk_reading_keeps_bytes_without_a_percent_as_today()
    {
        var snapshot = Reading(DiskListStatus.TimedOut) with { DiskUsagePercent = null };

        Assert.Equal(new DiskReading(null, 400, 1000, null), DiskReadings.Effective(snapshot, DiskHealthSource.SystemDisk));
    }

    [Fact]
    public void The_fullest_disk_reading_takes_percent_and_bytes_from_the_same_disk()
    {
        var data = new ServerDiskUsage("/data", 4000, 3800, 95, false);
        var snapshot = Reading(DiskListStatus.Complete, root: 40, others: [Disk("/srv", 60), data]);

        Assert.Equal(new DiskReading(95, 3800, 4000, data), DiskReadings.Effective(snapshot, DiskHealthSource.FullestDisk));
        Assert.Equal(95, DiskReadings.HealthPercent(snapshot, DiskHealthSource.FullestDisk));
    }

    [Fact]
    public void A_held_fullest_disk_is_the_reading_with_its_last_values()
    {
        var held = new ServerDiskUsage("/data", 4000, 3800, 95, false) { IsHeld = true };
        var snapshot = Reading(DiskListStatus.Partial, root: 40, others: held);

        Assert.Same(held, DiskReadings.Effective(snapshot, DiskHealthSource.FullestDisk)!.Disk);
    }

    [Fact]
    public void A_root_fuller_than_the_list_is_the_system_disk_reading()
    {
        var snapshot = Reading(DiskListStatus.Partial, root: 90) with { Disks = [Disk("/data", 50)] };

        Assert.Equal(new DiskReading(90, 900, 1000, null), DiskReadings.Effective(snapshot, DiskHealthSource.FullestDisk));
    }

    [Fact]
    public void Without_a_list_the_fullest_disk_reading_is_the_system_disk_reading()
    {
        var snapshot = Reading(DiskListStatus.Failed, root: 70);

        Assert.Equal(
            DiskReadings.Effective(snapshot, DiskHealthSource.SystemDisk),
            DiskReadings.Effective(snapshot, DiskHealthSource.FullestDisk));
    }

    [Fact]
    public void No_snapshot_has_no_reading()
    {
        Assert.Null(DiskReadings.Effective(null, DiskHealthSource.SystemDisk));
        Assert.Null(DiskReadings.Effective(null, DiskHealthSource.FullestDisk));
    }

    [Fact]
    public void Exit_0_without_the_critical_disk_is_silent_and_immediate()
    {
        var server = new Server();
        Assert.Equal(ServerHealth.Critical, server.Cycle(Reading(DiskListStatus.Complete, others: Disk("/data", 95)), Start).Health);

        var cycle = server.Cycle(Reading(DiskListStatus.Complete), Start.AddMinutes(1));

        Assert.Equal(ServerHealth.Healthy, cycle.Health);
        Assert.True(cycle.Silent);
    }

    [Fact]
    public void Exit_1_without_the_critical_disk_stays_critical()
    {
        var server = new Server();
        server.Cycle(Reading(DiskListStatus.Complete, others: Disk("/data", 95)), Start);

        var cycle = server.Cycle(Reading(DiskListStatus.Partial), Start.AddMinutes(1));

        Assert.Equal(ServerHealth.Critical, cycle.Health);
        Assert.False(cycle.Silent);
    }

    [Theory]
    [InlineData(DiskListStatus.TimedOut)]
    [InlineData(DiskListStatus.Failed)]
    [InlineData(DiskListStatus.Skipped)]
    [InlineData(DiskListStatus.Paused)]
    public void A_missing_list_keeps_a_critical_disk_critical(DiskListStatus status)
    {
        var server = new Server();
        server.Cycle(Reading(DiskListStatus.Complete, others: Disk("/data", 95)), Start);

        var cycle = server.Cycle(Reading(status), Start.AddMinutes(1));

        Assert.Equal(ServerHealth.Critical, cycle.Health);
        Assert.False(cycle.Silent);
    }

    [Fact]
    public void A_disk_held_for_one_hour_then_goes_silently()
    {
        var server = new Server();
        server.Cycle(Reading(DiskListStatus.Complete, others: Disk("/data", 95)), Start);
        for (var minute = 1; minute < 60; minute++)
        {
            Assert.Equal(ServerHealth.Critical, server.Cycle(Reading(DiskListStatus.Partial), Start.AddMinutes(minute)).Health);
        }

        var cycle = server.Cycle(Reading(DiskListStatus.Partial), Start.AddMinutes(60));

        Assert.Equal(ServerHealth.Healthy, cycle.Health);
        Assert.True(cycle.Silent);
    }

    [Fact]
    public void A_held_fullest_disk_leaves_a_history_gap_and_a_fresh_one_does_not()
    {
        var server = new Server();
        Assert.Equal(95, server.Cycle(Reading(DiskListStatus.Complete, others: Disk("/data", 95)), Start).History);

        Assert.Null(server.Cycle(Reading(DiskListStatus.TimedOut), Start.AddMinutes(1)).History);
        Assert.Equal(96, server.Cycle(Reading(DiskListStatus.Partial, others: Disk("/data", 96)), Start.AddMinutes(2)).History);
    }

    [Fact]
    public void A_held_disk_below_the_root_leaves_no_history_gap()
    {
        var server = new Server();
        server.Cycle(Reading(DiskListStatus.Complete, root: 60, others: Disk("/data", 30)), Start);

        Assert.Equal(61, server.Cycle(Reading(DiskListStatus.TimedOut, root: 61), Start.AddMinutes(1)).History);
    }

    [Fact]
    public void A_one_disk_server_with_failed_lists_has_no_history_gap()
    {
        var server = new Server();
        Assert.Equal(40, server.Cycle(Reading(DiskListStatus.Complete, root: 40), Start).History);

        foreach (var (status, minute) in new[] { (DiskListStatus.TimedOut, 1), (DiskListStatus.Failed, 2), (DiskListStatus.Paused, 3), (DiskListStatus.Skipped, 4) })
        {
            Assert.Equal(40 + minute, server.Cycle(Reading(status, root: 40 + minute), Start.AddMinutes(minute)).History);
        }
    }

    [Fact]
    public void A_server_that_never_gave_a_list_records_the_root_as_today()
    {
        var server = new Server();

        Assert.Equal(85, server.Cycle(Reading(DiskListStatus.TimedOut, root: 85), Start).History);
        Assert.Equal(ServerHealth.Warning, server.Health);
    }

    [Fact]
    public void A_disk_removed_while_the_cpu_becomes_critical_still_alerts()
    {
        var server = new Server();
        server.Cycle(Reading(DiskListStatus.Complete, others: Disk("/data", 85)), Start);

        var cycle = server.Cycle(Reading(DiskListStatus.Complete, cpu: 99), Start.AddMinutes(1));

        Assert.Equal(ServerHealth.Critical, cycle.Health);
        Assert.False(cycle.Silent);
    }

    [Fact]
    public void A_recovery_that_does_not_come_from_the_removed_disk_is_not_silent()
    {
        var server = new Server();
        server.Cycle(Reading(DiskListStatus.Complete, cpu: 99, others: Disk("/data", 30)), Start);

        var cycle = server.Cycle(Reading(DiskListStatus.Complete, cpu: 10), Start.AddMinutes(1));

        Assert.Equal(ServerHealth.Healthy, cycle.Health);
        Assert.False(cycle.Silent);
    }

    [Fact]
    public void A_recovery_without_a_removed_disk_is_not_silent()
    {
        var server = new Server();
        server.Cycle(Reading(DiskListStatus.Complete, others: Disk("/data", 95)), Start);

        var cycle = server.Cycle(Reading(DiskListStatus.Complete, others: Disk("/data", 50)), Start.AddMinutes(1));

        Assert.Equal(ServerHealth.Healthy, cycle.Health);
        Assert.False(cycle.Silent);
    }

    [Fact]
    public void With_the_system_disk_source_a_removal_is_never_silent()
    {
        var server = new Server(DiskHealthSource.SystemDisk);
        server.Cycle(Reading(DiskListStatus.Complete, cpu: 99, others: Disk("/data", 95)), Start);

        var cycle = server.Cycle(Reading(DiskListStatus.Complete, cpu: 10), Start.AddMinutes(1));

        Assert.Equal(ServerHealth.Healthy, cycle.Health);
        Assert.False(cycle.Silent);
    }

    [Theory]
    [InlineData(ServerHealth.Healthy)]
    [InlineData(ServerHealth.Unknown)]
    [InlineData(ServerHealth.Offline)]
    public void Only_a_recovery_from_warning_or_critical_is_ever_silenced(ServerHealth previous)
    {
        var snapshot = Reading(DiskListStatus.Complete);

        Assert.False(DiskReadings.IsSilentRecovery(
            previous,
            ServerHealth.Healthy,
            snapshot,
            [Disk("/data", 95)],
            MonitoringThresholds.Default,
            DiskHealthSource.FullestDisk));
    }
}
