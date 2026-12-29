using Microsoft.Extensions.Time.Testing;
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Fakes;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Monitoring;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// SVA-71 PR 2: the store publishes each successful snapshot with the server's effective disk state, built once per
/// collection, and says which disks left it. The state starts clean for another host or port and after a removal.
/// </summary>
public sealed class ServerMetricsStoreDiskStateTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeMetricsCollector _collector = new();

    private static ServerDiskUsage Disk(string path, double percent) =>
        new(path, 1000, (long)(percent * 10), percent, IsSystemDisk: path == "/");

    // No disks means no list, as the collection gives it (null, never an empty list).
    private static ServerMetricsCollectionResult Reading(Server server, DiskListStatus status, params ServerDiskUsage[] disks) =>
        TestData.Success(TestData.Snapshot(server.Id, cpu: 10, diskPercent: 40, diskUsed: 400, diskTotal: 1000) with
        {
            Disks = disks.Length == 0 ? null : disks,
            DiskListStatus = status
        });

    private async Task<ServerMetricsCollectionResult> RefreshAsync(ServerMetricsStore store, Server server, ServerMetricsCollectionResult result)
    {
        _collector.Result = result;
        return await store.RefreshAsync(server);
    }

    [Fact]
    public async Task A_partial_list_publishes_the_held_disk_to_every_reader()
    {
        var server = TestData.LinuxServer();
        var store = new ServerMetricsStore(_collector, _clock);
        await RefreshAsync(store, server, Reading(server, DiskListStatus.Complete, Disk("/", 40), Disk("/srv", 70)));

        var result = await RefreshAsync(store, server, Reading(server, DiskListStatus.Partial, Disk("/", 41)));

        var disks = result.Snapshot!.Disks!;
        Assert.Equal(["/", "/srv"], disks.Select(disk => disk.Path));
        Assert.False(disks[0].IsHeld);
        Assert.Equal(41, disks[0].UsagePercent);
        Assert.True(disks[1].IsHeld);
        Assert.Empty(result.RemovedDisks);
        Assert.Same(result.Snapshot, store.GetLastSnapshot(server.Id));
    }

    [Fact]
    public async Task A_complete_list_removes_a_missing_disk_and_says_so()
    {
        var server = TestData.LinuxServer();
        var store = new ServerMetricsStore(_collector, _clock);
        await RefreshAsync(store, server, Reading(server, DiskListStatus.Complete, Disk("/", 40), Disk("/srv", 97)));

        var result = await RefreshAsync(store, server, Reading(server, DiskListStatus.Complete, Disk("/", 40)));

        Assert.Equal(["/"], result.Snapshot!.Disks!.Select(disk => disk.Path));
        Assert.Equal("/srv", Assert.Single(result.RemovedDisks).Path);
    }

    [Fact]
    public async Task A_held_disk_leaves_after_an_hour_without_a_fresh_reading()
    {
        var server = TestData.LinuxServer();
        var store = new ServerMetricsStore(_collector, _clock);
        await RefreshAsync(store, server, Reading(server, DiskListStatus.Complete, Disk("/", 40), Disk("/srv", 97)));

        _clock.Advance(EffectiveDiskTracker.MaximumHold - TimeSpan.FromSeconds(1));
        Assert.True((await RefreshAsync(store, server, Reading(server, DiskListStatus.TimedOut))).Snapshot!.Disks![1].IsHeld);

        _clock.Advance(TimeSpan.FromSeconds(1));
        var result = await RefreshAsync(store, server, Reading(server, DiskListStatus.TimedOut));
        Assert.Equal(["/"], result.Snapshot!.Disks!.Select(disk => disk.Path));
        Assert.Equal("/srv", Assert.Single(result.RemovedDisks).Path);
    }

    [Fact]
    public async Task A_failed_collection_leaves_the_state_alone()
    {
        var server = TestData.LinuxServer();
        var store = new ServerMetricsStore(_collector, _clock);
        await RefreshAsync(store, server, Reading(server, DiskListStatus.Complete, Disk("/", 40), Disk("/srv", 70)));

        await RefreshAsync(store, server, TestData.Failure(MetricsCollectionErrorCode.TimedOut));
        var result = await RefreshAsync(store, server, Reading(server, DiskListStatus.Paused));

        Assert.Equal(["/", "/srv"], result.Snapshot!.Disks!.Select(disk => disk.Path));
        Assert.True(result.Snapshot.Disks![1].IsHeld);
    }

    [Theory]
    [InlineData("10.0.0.99", 22)]
    [InlineData("10.0.0.5", 2222)]
    public async Task Another_host_or_port_starts_clean(string host, int port)
    {
        var server = TestData.LinuxServer();
        var store = new ServerMetricsStore(_collector, _clock);
        await RefreshAsync(store, server, Reading(server, DiskListStatus.Complete, Disk("/", 40), Disk("/srv", 70)));

        var moved = server with { Host = host, Port = port };
        var result = await RefreshAsync(store, moved, Reading(moved, DiskListStatus.TimedOut));

        // Never a list from this machine: as today, no disks and nothing removed.
        Assert.Null(result.Snapshot!.Disks);
        Assert.Empty(result.RemovedDisks);
    }

    [Fact]
    public async Task The_same_host_in_another_case_keeps_the_state()
    {
        var server = TestData.LinuxServer();
        var store = new ServerMetricsStore(_collector, _clock);
        await RefreshAsync(store, server, Reading(server, DiskListStatus.Complete, Disk("/", 40), Disk("/srv", 70)));

        var same = server with { Host = " 10.0.0.5 " };
        var result = await RefreshAsync(store, same, Reading(same, DiskListStatus.TimedOut));

        Assert.Equal(["/", "/srv"], result.Snapshot!.Disks!.Select(disk => disk.Path));
    }

    [Fact]
    public async Task A_removed_server_starts_clean()
    {
        var server = TestData.LinuxServer();
        var store = new ServerMetricsStore(_collector, _clock);
        await RefreshAsync(store, server, Reading(server, DiskListStatus.Complete, Disk("/", 40), Disk("/srv", 70)));

        store.Remove(server.Id);
        var result = await RefreshAsync(store, server, Reading(server, DiskListStatus.TimedOut));

        Assert.Null(result.Snapshot!.Disks);
    }

    [Fact]
    public async Task Without_any_list_the_snapshot_is_published_as_it_came()
    {
        var server = TestData.LinuxServer();
        var store = new ServerMetricsStore(_collector, _clock);
        var reading = Reading(server, DiskListStatus.NotRead);

        var result = await RefreshAsync(store, server, reading);

        Assert.Same(reading.Snapshot, result.Snapshot);
        Assert.Empty(result.RemovedDisks);
    }
}
