using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Fakes;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Interfaces;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Monitoring;
using ServerMonitor.WidgetContract;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// SVA-4: a rename, hide or delete saves the server list first and <c>widget-state.json</c> later, on the
/// recorder's drain. These tests inject the two faults between those writes, deterministically:
/// <list type="bullet">
/// <item>a crash: the app dies after the list is saved and before the widget write runs, so the next
/// session starts with a new fleet and the old snapshot on disk;</item>
/// <item>a failed widget write: the fleet-change write throws, then the app closes.</item>
/// </list>
/// The "disk" is <see cref="DiskWidgetStateStore"/>: it survives sessions, as the real file does. Each
/// session is a fresh recorder over the same disk, exactly like an app restart. No clock advance and no
/// cycle completion happen in the second session, so only the startup path can heal the file: the old
/// name must not wait for the first collection.
/// </summary>
public sealed class WidgetSnapshotFleetRecoveryTests
{
    private static readonly DateTimeOffset LastSession = new(2026, 12, 22, 21, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = LastSession.AddMinutes(30);
    private static readonly Guid HomeId = new("0f6c6a55-3d3c-4a5e-9a52-6a0a4e7d1c01");
    private static readonly Guid NasId = new("0f6c6a55-3d3c-4a5e-9a52-6a0a4e7d1c02");
    private static readonly TimeSpan SafetyNet = TimeSpan.FromSeconds(30);

    private static Server Server(Guid id, string name, bool hidden = false) =>
        new() { Id = id, Name = name, IsHidden = hidden };

    private static WidgetServerState Entry(Guid id, string name, WidgetHealth health, double cpu) => new()
    {
        Id = id,
        DisplayName = name,
        Health = health,
        CpuUsagePercent = cpu,
        LastUpdatedUtc = LastSession,
        StaleAfterSeconds = WidgetSnapshotMapper.StaleAfterSeconds(30)
    };

    // What the last session wrote: both servers, with real readings.
    private static WidgetStateSnapshot LastSessionSnapshot(params WidgetServerState[] servers) => new()
    {
        SchemaVersion = WidgetSchema.CurrentVersion,
        GeneratedAtUtc = LastSession,
        OverallHealth = WidgetHealthPrecedence.Worst(servers.Select(s => s.Health)),
        Servers = servers
    };

    private static WidgetStateSnapshot TwoServersOnDisk() => LastSessionSnapshot(
        Entry(HomeId, "Home", WidgetHealth.Warning, 81),
        Entry(NasId, "NAS", WidgetHealth.Healthy, 12));

    private sealed class Session : IAsyncDisposable
    {
        public FakeTimeProvider Clock { get; } = new(Now);
        public FakeServerService Servers { get; } = new();
        public WidgetSnapshotRecorder Recorder { get; }
        public DiskWidgetStateStore Disk { get; }

        public Session(DiskWidgetStateStore disk, params Server[] fleet)
        {
            Disk = disk;
            Servers.Servers.AddRange(fleet);
            Recorder = new WidgetSnapshotRecorder(
                Servers,
                Servers,
                new ServerMonitoringStateStore(),
                new FakeServerMetricsStore(),
                MonitoringThresholds.Default,
                disk,
                NullLogger<WidgetSnapshotRecorder>.Instance,
                Clock);
        }

        /// <summary>Starts the session and waits until the startup decision has fully run.</summary>
        public async Task StartAndQuiesceAsync()
        {
            Recorder.Start();
            await Recorder.DrainForTesting.WaitAsync(SafetyNet);
        }

        public ValueTask DisposeAsync() => Recorder.DisposeAsync();
    }

    private static IReadOnlyList<string> Names(WidgetStateSnapshot? snapshot) =>
        snapshot is null ? [] : snapshot.Servers.Select(s => s.DisplayName).ToArray();

    // ---- Crash between the server save and the widget write ------------------------------------------

    [Fact]
    public async Task Crash_after_a_rename_is_healed_at_the_next_start_without_waiting_for_a_collection()
    {
        var disk = new DiskWidgetStateStore(TwoServersOnDisk());

        // The rename was saved; the app died before its widget write ran.
        await using var next = new Session(disk, Server(HomeId, "Garage"), Server(NasId, "NAS"));
        await next.StartAndQuiesceAsync();

        Assert.Equal(["Garage", "NAS"], Names(disk.Persisted));
    }

    [Fact]
    public async Task Crash_after_a_rename_keeps_the_last_readings_and_their_age()
    {
        var disk = new DiskWidgetStateStore(TwoServersOnDisk());

        await using var next = new Session(disk, Server(HomeId, "Garage"), Server(NasId, "NAS"));
        await next.StartAndQuiesceAsync();

        // Cortex L-1 still holds: the startup write never replaces real readings with "no data", and it
        // never makes the old readings look fresh.
        Assert.Equal(1, disk.Writes);
        var snapshot = Assert.IsType<WidgetStateSnapshot>(disk.Persisted);
        Assert.Equal(LastSession, snapshot.GeneratedAtUtc);
        var home = snapshot.Servers[0];
        Assert.Equal(HomeId, home.Id);
        Assert.Equal(WidgetHealth.Warning, home.Health);
        Assert.Equal(81, home.CpuUsagePercent);
        Assert.Equal(LastSession, home.LastUpdatedUtc);
        Assert.Equal(WidgetHealth.Warning, snapshot.OverallHealth);
        Assert.True(WidgetStateValidator.Validate(snapshot, Now).IsValid);
    }

    [Fact]
    public async Task Crash_after_a_hide_drops_the_hidden_server_at_the_next_start()
    {
        var disk = new DiskWidgetStateStore(TwoServersOnDisk());

        await using var next = new Session(disk, Server(HomeId, "Home", hidden: true), Server(NasId, "NAS"));
        await next.StartAndQuiesceAsync();

        Assert.Equal(["NAS"], Names(disk.Persisted));
        Assert.Equal(WidgetHealth.Healthy, disk.Persisted!.OverallHealth); // the hidden Warning is gone
    }

    [Fact]
    public async Task Crash_after_a_delete_drops_the_deleted_server_at_the_next_start()
    {
        var disk = new DiskWidgetStateStore(TwoServersOnDisk());

        await using var next = new Session(disk, Server(NasId, "NAS"));
        await next.StartAndQuiesceAsync();

        Assert.Equal(["NAS"], Names(disk.Persisted));
    }

    [Fact]
    public async Task Crash_after_deleting_the_last_server_leaves_an_empty_widget_at_the_next_start()
    {
        var disk = new DiskWidgetStateStore(LastSessionSnapshot(Entry(HomeId, "Home", WidgetHealth.Healthy, 5)));

        await using var next = new Session(disk);
        await next.StartAndQuiesceAsync();

        Assert.Empty(Names(disk.Persisted));
    }

    [Fact]
    public async Task Crash_after_hiding_the_last_visible_server_leaves_an_empty_widget_at_the_next_start()
    {
        var disk = new DiskWidgetStateStore(LastSessionSnapshot(Entry(HomeId, "Home", WidgetHealth.Healthy, 5)));

        await using var next = new Session(disk, Server(HomeId, "Home", hidden: true));
        await next.StartAndQuiesceAsync();

        Assert.Empty(Names(disk.Persisted));
    }

    // ---- The fleet-change widget write fails, then the app closes ------------------------------------

    [Fact]
    public async Task Failed_widget_write_after_a_rename_is_healed_at_the_next_start()
    {
        var disk = new DiskWidgetStateStore(TwoServersOnDisk());

        await using (var first = new Session(disk, Server(HomeId, "Home"), Server(NasId, "NAS")))
        {
            await first.StartAndQuiesceAsync();
            disk.FailWith = new IOException("disk full");
            first.Servers.Servers[0] = Server(HomeId, "Garage");
            first.Servers.RaiseChanged();
            await first.Recorder.DrainForTesting.WaitAsync(SafetyNet);
            Assert.Equal(1, disk.FailedWrites); // the fault really hit the fleet-change write
        }

        Assert.Equal(["Home", "NAS"], Names(disk.Persisted)); // the old name is what the widget shows now

        disk.FailWith = null;
        await using var next = new Session(disk, Server(HomeId, "Garage"), Server(NasId, "NAS"));
        await next.StartAndQuiesceAsync();

        Assert.Equal(["Garage", "NAS"], Names(disk.Persisted));
    }

    [Fact]
    public async Task Failed_widget_write_after_a_hide_is_healed_at_the_next_start()
    {
        var disk = new DiskWidgetStateStore(TwoServersOnDisk());

        await using (var first = new Session(disk, Server(HomeId, "Home"), Server(NasId, "NAS")))
        {
            await first.StartAndQuiesceAsync();
            disk.FailWith = new UnauthorizedAccessException();
            first.Servers.Servers[0] = Server(HomeId, "Home", hidden: true);
            first.Servers.RaiseChanged();
            await first.Recorder.DrainForTesting.WaitAsync(SafetyNet);
            Assert.Equal(1, disk.FailedWrites);
        }

        disk.FailWith = null;
        await using var next = new Session(disk, Server(HomeId, "Home", hidden: true), Server(NasId, "NAS"));
        await next.StartAndQuiesceAsync();

        Assert.Equal(["NAS"], Names(disk.Persisted));
    }

    [Fact]
    public async Task Failed_widget_write_after_deleting_the_last_server_is_healed_at_the_next_start()
    {
        var disk = new DiskWidgetStateStore(LastSessionSnapshot(Entry(HomeId, "Home", WidgetHealth.Healthy, 5)));

        await using (var first = new Session(disk, Server(HomeId, "Home")))
        {
            await first.StartAndQuiesceAsync();
            disk.FailWith = new IOException("disk full");
            first.Servers.Servers.Clear();
            first.Servers.RaiseChanged();
            await first.Recorder.DrainForTesting.WaitAsync(SafetyNet);
            Assert.Equal(1, disk.FailedWrites);
        }

        disk.FailWith = null;
        await using var next = new Session(disk);
        await next.StartAndQuiesceAsync();

        Assert.Empty(Names(disk.Persisted));
    }

    // ---- What the startup path must still NOT do -------------------------------------------------------

    [Fact]
    public async Task Start_with_the_same_fleet_on_disk_writes_nothing()
    {
        var disk = new DiskWidgetStateStore(TwoServersOnDisk());

        await using var next = new Session(disk, Server(HomeId, "Home"), Server(NasId, "NAS"));
        await next.StartAndQuiesceAsync();

        Assert.Equal(0, disk.Writes); // L-1: the first cycle writes; nothing to correct at startup
    }

    [Fact]
    public async Task Start_with_no_snapshot_on_disk_writes_nothing_while_servers_exist()
    {
        var disk = new DiskWidgetStateStore(initial: null);

        await using var next = new Session(disk, Server(HomeId, "Home"));
        await next.StartAndQuiesceAsync();

        Assert.Equal(0, disk.Writes);
    }

    [Fact]
    public async Task Start_with_an_invalid_snapshot_on_disk_writes_nothing()
    {
        // Untrusted file: a snapshot from the future (beyond the allowed skew) fails validation, so the
        // startup path never republishes it; the first cycle writes a fresh one.
        var future = TwoServersOnDisk() with { GeneratedAtUtc = Now.AddHours(1) };
        var disk = new DiskWidgetStateStore(future);

        await using var next = new Session(disk, Server(NasId, "NAS"));
        await next.StartAndQuiesceAsync();

        Assert.Equal(1, disk.Reads);
        Assert.Equal(0, disk.Writes);
    }

    [Fact]
    public async Task A_failing_read_back_is_isolated_and_the_first_cycle_still_writes()
    {
        var disk = new DiskWidgetStateStore(TwoServersOnDisk()) { ReadFailsWith = new IOException("locked") };

        await using var next = new Session(disk, Server(HomeId, "Garage"), Server(NasId, "NAS"));
        await next.StartAndQuiesceAsync(); // must not throw into startup
        Assert.Equal(0, disk.Writes);

        next.Recorder.OnCycleCompleted(new MonitoringCycleCompletion
        {
            ServerId = HomeId,
            CapturedAtUtc = Now,
            Outcome = MonitoringOutcome.Success,
            Health = ServerHealth.Healthy,
            Snapshot = null
        });
        await next.Recorder.DrainForTesting.WaitAsync(SafetyNet);

        Assert.Equal(["Garage", "NAS"], Names(disk.Persisted));
    }

    [Fact]
    public async Task Fleet_change_writes_do_not_read_the_file_back()
    {
        // The read-back belongs to startup only: a fleet change in this session writes the live fleet.
        var disk = new DiskWidgetStateStore(TwoServersOnDisk());

        await using var session = new Session(disk, Server(HomeId, "Home"), Server(NasId, "NAS"));
        await session.StartAndQuiesceAsync();
        session.Servers.Servers[0] = Server(HomeId, "Garage");
        session.Servers.RaiseChanged();
        await session.Recorder.DrainForTesting.WaitAsync(SafetyNet);

        Assert.Equal(1, disk.Reads); // the startup one
        Assert.Equal(["Garage", "NAS"], Names(disk.Persisted));
        Assert.Null(disk.Persisted!.Servers[0].CpuUsagePercent); // live stores: no reading yet this session
    }

    /// <summary>
    /// The widget file as a disk that outlives a session: <see cref="Persisted"/> is what the widget
    /// provider would read. A failed write leaves it untouched, as the atomic writer guarantees (§13).
    /// </summary>
    private sealed class DiskWidgetStateStore(WidgetStateSnapshot? initial) : IWidgetStateWriter, IWidgetStateReadBack
    {
        private readonly object _sync = new();
        private WidgetStateSnapshot? _persisted = initial;
        private int _writes;
        private int _failedWrites;

        public Exception? FailWith { get; set; }

        public Exception? ReadFailsWith { get; set; }

        public int Reads => Volatile.Read(ref _reads);

        private int _reads;

        public Task<WidgetStateSnapshot?> TryReadLastWrittenAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _reads);
            if (ReadFailsWith is { } failure)
            {
                throw failure;
            }

            return Task.FromResult(Persisted);
        }

        public WidgetStateSnapshot? Persisted { get { lock (_sync) { return _persisted; } } }

        public int Writes => Volatile.Read(ref _writes);

        public int FailedWrites => Volatile.Read(ref _failedWrites);

        public Task WriteAsync(WidgetStateSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _writes);
            if (FailWith is { } failure)
            {
                Interlocked.Increment(ref _failedWrites);
                throw failure;
            }

            // Round-trip through the wire format, as the real file does.
            var bytes = WidgetStateSerializer.SerializeToUtf8Bytes(snapshot);
            lock (_sync)
            {
                _persisted = WidgetStateSerializer.TryDeserialize(bytes);
            }

            return Task.CompletedTask;
        }
    }
}
