using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Fakes;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Monitoring;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// Behavioural tests for the monitoring engine. They are deterministic: the scheduling
/// intervals are pushed far into the (fake) future so the automatic timer never fires, and
/// every collection is driven through <see cref="MonitoringEngine.RefreshNowAsync"/>, which
/// wakes the per-server loop via its wait signal rather than the clock. This exercises the
/// real loop, retry policy and state application without depending on wall-clock timing.
/// </summary>
public sealed class MonitoringEngineTests
{
    // Deadlock guard only (the class-wide bound below): a logic bug fails the test instead of hanging the run. Nothing
    // waits for it to elapse; every wait in this class is released by an engine event.
    private static CancellationToken TestTimeout => new CancellationTokenSource(DeadlockGuard).Token;

    private static MonitoringOptions ManualDrive(IReadOnlyList<TimeSpan>? retryDelays = null) => new()
    {
        InitialDelay = TimeSpan.FromHours(1),
        StartupStagger = TimeSpan.Zero,
        AttentionInterval = TimeSpan.FromHours(1),
        RetryDelays = retryDelays ?? [],
    };

    [Fact]
    public async Task RefreshNowAsync_MonitoredServerHealthy_AppliesHealthyState()
    {
        var server = TestData.LinuxServer();
        await using var h = await StartAsync(ManualDrive(), server);

        var result = await h.Engine.RefreshNowAsync(server.Id, TestTimeout);

        Assert.True(result.IsSuccess);
        var state = h.State.Get(server.Id);
        Assert.Equal(ServerHealth.Healthy, state.Health);
        Assert.False(state.IsRefreshing);
        Assert.Equal(0, state.ConsecutiveFailures);
        Assert.NotNull(state.LastSuccessAt);
        Assert.False(state.IsStale);
        Assert.Equal(1, h.Store.CallCount);
    }

    [Fact]
    public async Task RefreshNowAsync_MetricOverCriticalThreshold_AppliesCriticalState()
    {
        var server = TestData.LinuxServer();
        await using var h = await StartAsync(ManualDrive(), server);
        h.Store.ResultFactory = (s, _) => TestData.Success(TestData.Snapshot(s.Id, cpu: 99));

        var result = await h.Engine.RefreshNowAsync(server.Id, TestTimeout);

        Assert.True(result.IsSuccess);
        Assert.Equal(ServerHealth.Critical, h.State.Get(server.Id).Health);
    }

    [Fact]
    public async Task RefreshNowAsync_TransientFailurePersists_GoesOfflineAfterRetries()
    {
        var server = TestData.LinuxServer();
        // Two retry delays => three attempts per cycle. ConnectionFailed with no carried
        // SshConnectionResult classifies as transient (Retryable), so all attempts run.
        await using var h = await StartAsync(ManualDrive([TimeSpan.Zero, TimeSpan.Zero]), server);
        h.Store.ResultFactory = (_, _) => TestData.Failure(MetricsCollectionErrorCode.ConnectionFailed);

        var result = await h.Engine.RefreshNowAsync(server.Id, TestTimeout);

        Assert.False(result.IsSuccess);
        Assert.Equal(MetricsCollectionErrorCode.ConnectionFailed, result.ErrorCode);
        var state = h.State.Get(server.Id);
        Assert.Equal(ServerHealth.Offline, state.Health);
        Assert.Equal(1, state.ConsecutiveFailures);
        Assert.Equal(3, h.Store.CallCount);
    }

    [Fact]
    public async Task RefreshNowAsync_TransientThenSuccess_RecoversWithinCycle()
    {
        var server = TestData.LinuxServer();
        await using var h = await StartAsync(ManualDrive([TimeSpan.Zero]), server);
        h.Store.ResultFactory = (s, index) => index == 0
            ? TestData.Failure(MetricsCollectionErrorCode.TimedOut)
            : TestData.Success(TestData.Snapshot(s.Id, cpu: 5));

        var result = await h.Engine.RefreshNowAsync(server.Id, TestTimeout);

        Assert.True(result.IsSuccess);
        Assert.Equal(ServerHealth.Healthy, h.State.Get(server.Id).Health);
        Assert.Equal(2, h.Store.CallCount);
    }

    [Fact]
    public async Task RefreshNowAsync_AuthenticationFailure_AppliesUnknownAndDoesNotRetry()
    {
        var server = TestData.LinuxServer();
        // Retry budget available (one delay), but a non-retryable auth failure must break out
        // after the first attempt: the collector is called exactly once.
        await using var h = await StartAsync(ManualDrive([TimeSpan.Zero]), server);
        h.Store.ResultFactory = (_, _) => TestData.Failure(
            MetricsCollectionErrorCode.ConnectionFailed,
            TestData.Connected() with
            {
                State = ServerConnectionState.AuthenticationFailed,
                ErrorCode = SshConnectionErrorCode.AuthenticationFailed
            });

        var result = await h.Engine.RefreshNowAsync(server.Id, TestTimeout);

        Assert.False(result.IsSuccess);
        var state = h.State.Get(server.Id);
        Assert.Equal(ServerHealth.Unknown, state.Health);
        Assert.Equal(1, state.ConsecutiveFailures);
        Assert.Equal(1, h.Store.CallCount);
    }

    [Fact]
    public async Task RefreshNowAsync_UnsupportedOperatingSystem_RunsOneOffCollection()
    {
        // Unknown OS is never scheduled, but a manual refresh still performs a single
        // collection so the button works and state is published.
        var server = TestData.LinuxServer(os: ServerOperatingSystem.Unknown);
        await using var h = await StartAsync(ManualDrive(), server);

        var result = await h.Engine.RefreshNowAsync(server.Id, TestTimeout);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, h.Store.CallCount);
        Assert.Equal(ServerHealth.Healthy, h.State.Get(server.Id).Health);
    }

    [Fact]
    public async Task RefreshNowAsync_UnknownServerId_ReturnsInvalidConfiguration()
    {
        await using var h = await StartAsync(ManualDrive());

        var result = await h.Engine.RefreshNowAsync(Guid.NewGuid(), TestTimeout);

        Assert.False(result.IsSuccess);
        Assert.Equal(MetricsCollectionErrorCode.InvalidConfiguration, result.ErrorCode);
        Assert.Equal(0, h.Store.CallCount);
    }

    [Fact]
    public async Task ServersChanged_ServerAdded_StartsMonitoringIt()
    {
        await using var h = await StartAsync(ManualDrive());
        var server = TestData.LinuxServer();

        h.Service.Servers.Add(server);
        h.Service.RaiseChanged();

        // Reconcile runs on the change event; wait for the new monitor's initial state.
        await WaitForStoreAsync(h.State, () => h.State.GetAll().Any(s => s.ServerId == server.Id));

        var result = await h.Engine.RefreshNowAsync(server.Id, TestTimeout);
        Assert.True(result.IsSuccess);
        Assert.Equal(ServerHealth.Healthy, h.State.Get(server.Id).Health);
    }

    [Fact]
    public async Task ServersChanged_ServerRemoved_StopsMonitoringAndClearsState()
    {
        var server = TestData.LinuxServer();
        await using var h = await StartAsync(ManualDrive(), server);
        await WaitForStoreAsync(h.State, () => h.State.GetAll().Any(s => s.ServerId == server.Id));

        h.Service.Servers.Clear();
        h.Service.RaiseChanged();

        await WaitForStoreAsync(h.State, () => h.State.GetAll().All(s => s.ServerId != server.Id));
    }

    [Fact]
    public async Task ScheduledFailureLongAfterLastSuccess_MarksStale()
    {
        // The first (and only) success stamps LastSuccessAt at the fake start time; the next scheduled
        // cycle fails. With the clock exactly 30 s on (past twice the 10 s interval, i.e. past the 20 s
        // stale bound), a failing cycle must report the prior reading as stale without moving LastSuccessAt.
        //
        // Deterministic: no polling and no "nudge until it happens". The test waits on the state store's
        // own change events and on the engine actually parking on its 10 s interval timer, then advances
        // the fake clock ONCE. (The previous wall-clock polling loop failed on a slow CI runner before the
        // first cycle had even been scheduled — run 37057158486, attempt 1.)
        var server = TestData.LinuxServer(refreshIntervalSeconds: 10);
        var options = new MonitoringOptions
        {
            InitialDelay = TimeSpan.Zero, // collect immediately, at the fake start time
            StartupStagger = TimeSpan.Zero,
            AttentionInterval = TimeSpan.FromSeconds(10),
            RetryDelays = [],
        };
        var service = new FakeServerService();
        service.Servers.Add(server);
        // Scripted BEFORE the engine starts, so the immediate first cycle can never see another script.
        var store = new ScriptedMetricsStore
        {
            ResultFactory = (s, index) => index == 0
                ? TestData.Success(TestData.Snapshot(s.Id, cpu: 5))
                : TestData.Failure(MetricsCollectionErrorCode.TimedOut)
        };
        var states = new ServerMonitoringStateStore();
        var time = new TimerRecordingTimeProvider();
        var startedAt = time.GetUtcNow();
        var engine = new MonitoringEngine(service, store, states, NullLogger<MonitoringEngine>.Instance, time, options);
        await using var h = new Harness(engine, service, store, states, time);

        var firstSuccess = WaitForStateAsync(states, server.Id, state => state.LastSuccessAt is not null);
        var intervalTimer = time.TimerCreatedAsync(TimeSpan.FromSeconds(10));
        await engine.StartMonitoringAsync();

        await firstSuccess; // the immediate first cycle succeeded (the clock is frozen meanwhile)
        Assert.Equal(startedAt, states.Get(server.Id).LastSuccessAt);

        await intervalTimer.WaitAsync(DeadlockGuard); // the loop is parked on its 10 s interval timer
        var offline = WaitForStateAsync(states, server.Id, state => state.Health == ServerHealth.Offline);
        time.Advance(TimeSpan.FromSeconds(30));        // fires that timer once: one scheduled, failing cycle
        await offline;

        var state = states.Get(server.Id);
        Assert.True(state.IsStale);
        Assert.Equal(startedAt, state.LastSuccessAt); // never moved backwards by a failure
        Assert.Equal(2, store.CallCount);             // exactly the success and the one scheduled failure
    }

    [Fact]
    public async Task ManualRefresh_RestartsTheServerInterval()
    {
        // Interval 10 s, but the automatic timer is parked far in the future so the only cycles
        // are the manual ones. After each manual refresh the loop reparks a fresh interval, so
        // advancing the clock by less than one interval past a manual never produces an auto
        // cycle — even once the total elapsed time exceeds a single interval.
        //
        // Each advance is made only once the loop is parked on the interval timer that manual refresh armed
        // (RefreshNowAsync returns when the collection completes, a moment BEFORE the loop re-arms its timer). An
        // advance in that window would arm the timer after the advanced clock and the "no auto cycle" checks below
        // would pass vacuously.
        var server = TestData.LinuxServer(refreshIntervalSeconds: 10);
        var interval = TimeSpan.FromSeconds(10);
        await using var h = await StartAsync(ManualDrive(), server);

        await h.Engine.RefreshNowAsync(server.Id, TestTimeout);
        Assert.Equal(1, h.Store.CallCount);
        await h.Time.TimerCreatedAsync(interval, occurrence: 1).WaitAsync(DeadlockGuard);

        h.Time.Advance(TimeSpan.FromSeconds(9)); // < interval since the manual refresh
        Assert.Equal(1, h.Store.CallCount);

        await h.Engine.RefreshNowAsync(server.Id, TestTimeout); // manual again resets the countdown
        Assert.Equal(2, h.Store.CallCount);
        await h.Time.TimerCreatedAsync(interval, occurrence: 2).WaitAsync(DeadlockGuard);

        h.Time.Advance(TimeSpan.FromSeconds(9)); // total elapsed now 18 s > interval, but < interval since manual
        Assert.Equal(2, h.Store.CallCount); // no stray auto cycle: the manual reset the schedule
    }

    [Fact]
    public async Task ManualRefresh_DuringScheduledCollection_JoinsItWithoutImmediateDuplicate()
    {
        var server = TestData.LinuxServer(refreshIntervalSeconds: 10);
        var service = new FakeServerService();
        service.Servers.Add(server);
        var store = new ScriptedMetricsStore();
        var state = new ServerMonitoringStateStore();
        var time = new TimerRecordingTimeProvider();
        using var collecting = new SemaphoreSlim(0);
        using var release = new SemaphoreSlim(0);
        store.ResultFactory = (current, index) =>
        {
            if (index == 0)
            {
                collecting.Release();
                release.Wait(TestTimeout);
            }

            return TestData.Success(TestData.Snapshot(current.Id, cpu: 5));
        };
        var options = new MonitoringOptions
        {
            InitialDelay = TimeSpan.Zero,
            StartupStagger = TimeSpan.Zero,
            AttentionInterval = TimeSpan.FromSeconds(10),
            RetryDelays = []
        };
        await using var engine = new MonitoringEngine(
            service, store, state, NullLogger<MonitoringEngine>.Instance, time, options);
        await engine.StartMonitoringAsync();
        Assert.True(await collecting.WaitAsync(DeadlockGuard));

        // The scheduled cycle is already inside the collector. Manual refresh must join this
        // single flight and must not leave its wake signal armed for a second immediate cycle.
        var manual = engine.RefreshNowAsync(server.Id, TestTimeout);
        release.Release();

        Assert.True((await manual).IsSuccess);
        // Parked on its 10 s interval timer. The signal is raised AFTER the timer is registered (the old signalling
        // provider raised it before, so an advance could land before the timer existed and never reach it).
        await time.TimerCreatedAsync(TimeSpan.FromSeconds(10)).WaitAsync(DeadlockGuard);
        Assert.Equal(1, store.CallCount);

        time.Advance(TimeSpan.FromSeconds(9));
        Assert.Equal(1, store.CallCount);

        time.Advance(TimeSpan.FromSeconds(1));
        await WaitForStoreAsync(state, () => store.CallCount == 2); // the cycle's state is applied after the call
        Assert.Equal(2, store.CallCount);
    }

    [Fact]
    public async Task LongClockJump_ProducesExactlyOneCatchUpCycle()
    {
        // Simulates system sleep/resume: the scheduler uses a single one-shot delay per cycle
        // (via TimeProvider), so one large clock jump fires that one timer once rather than
        // replaying every interval that elapsed while suspended - and it DOES fire it, so
        // monitoring resumes.
        //
        // Deterministic: no sleeps. The old version slept 50 ms / 150 ms and asserted "<= 1",
        // which a slow runner turned into a false pass (nothing had run yet, so 0 <= 1). Here
        // the clock is advanced only once the loop is parked on its interval timer, and the
        // count is read only once the loop has re-parked on a FRESH interval timer: after
        // that, with the clock frozen, no further cycle can run, so the count is final.
        var server = TestData.LinuxServer(refreshIntervalSeconds: 10);
        var interval = TimeSpan.FromSeconds(10);
        await using var h = await StartAsync(ManualDrive(), server);

        await h.Engine.RefreshNowAsync(server.Id, TestTimeout);
        await h.Time.TimerCreatedAsync(interval, occurrence: 1).WaitAsync(DeadlockGuard); // parked
        var before = h.Store.CallCount;

        h.Time.Advance(TimeSpan.FromHours(1)); // a whole hour "missed" while asleep
        await h.Time.TimerCreatedAsync(interval, occurrence: 2).WaitAsync(DeadlockGuard); // re-parked

        Assert.Equal(before + 1, h.Store.CallCount); // exactly one catch-up: no replay, no stall
    }

    [Fact]
    public async Task StopMonitoringAsync_IsIdempotent()
    {
        var server = TestData.LinuxServer();
        var h = await StartAsync(ManualDrive(), server);

        await h.Engine.StopMonitoringAsync();
        await h.Engine.StopMonitoringAsync();

        await h.DisposeAsync();
    }

    [Fact]
    public async Task StopDuringScheduledRefresh_CancelsAndDrainsCollection()
    {
        var server = TestData.LinuxServer();
        var service = new FakeServerService();
        service.Servers.Add(server);
        var store = new CancellationAwareMetricsStore();
        var engine = new MonitoringEngine(
            service,
            store,
            new ServerMonitoringStateStore(),
            NullLogger<MonitoringEngine>.Instance,
            // A fake clock that is never advanced: the engine's bounded drain (5 s on its clock) can then never expire,
            // so StopMonitoringAsync can only return by actually draining the cancelled collection. With the system
            // clock a slow runner could hit that bound and return before the collection observed its cancellation.
            new FakeTimeProvider(),
            new MonitoringOptions
            {
                InitialDelay = TimeSpan.Zero,
                StartupStagger = TimeSpan.Zero,
                AttentionInterval = TimeSpan.FromHours(1),
                RetryDelays = []
            });
        await using var lifetime = engine;
        await engine.StartMonitoringAsync();
        await store.Entered.Task.WaitAsync(DeadlockGuard);

        await engine.StopMonitoringAsync().WaitAsync(DeadlockGuard);

        Assert.True(store.Cancelled.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task RefreshNow_WhileServerRemovedConcurrently_CompletesAndDoesNotHang()
    {
        // Regression for the manual-refresh orphan race: a manual refresh in flight while its
        // server is removed must still complete. The engine enqueues the request under the same
        // reconcile gate that cancels and removes monitors, so the loop's cancellation drain
        // always completes it — the caller (and the card's refresh spinner) never hangs.
        var server = TestData.LinuxServer();
        await using var h = await StartAsync(ManualDrive(), server);
        await WaitForStoreAsync(h.State, () => h.State.GetAll().Any(s => s.ServerId == server.Id));

        var collecting = new SemaphoreSlim(0);
        var proceed = new SemaphoreSlim(0);
        h.Store.ResultFactory = (s, _) =>
        {
            collecting.Release();                    // a collection is now in flight
            proceed.Wait(DeadlockGuard);             // hold it open until the test removes the server
            return TestData.Success(TestData.Snapshot(s.Id, cpu: 5));
        };

        var manual = h.Engine.RefreshNowAsync(server.Id, TestTimeout);
        Assert.True(await collecting.WaitAsync(DeadlockGuard)); // the loop picked up the manual

        // Remove the server mid-collection: reconcile cancels and removes the monitor.
        h.Service.Servers.Clear();
        h.Service.RaiseChanged();
        await WaitForStoreAsync(h.State, () => h.State.GetAll().All(s => s.ServerId != server.Id));

        proceed.Release(); // let the now-cancelled cycle finish and the loop unwind

        var result = await manual; // must not hang; TestTimeout would have cancelled it otherwise
        Assert.True(result.IsSuccess || result.ErrorCode == MetricsCollectionErrorCode.Cancelled);
    }

    [Fact]
    public async Task RemovedServer_IsReleasedOnlyOnceItsLoopEnds()
    {
        // Removing a server cancelled its token source but never disposed it, and that source is linked to the
        // engine's, so every removal leaked one until the app closed. It must be disposed, and only after the loop
        // that reads it has ended.
        var server = TestData.LinuxServer();
        var service = new FakeServerService();
        service.Servers.Add(server);
        var store = new HoldingMetricsStore();
        var states = new ServerMonitoringStateStore();
        await using var engine = new MonitoringEngine(
            service, store, states, NullLogger<MonitoringEngine>.Instance, new FakeTimeProvider(), new MonitoringOptions
            {
                InitialDelay = TimeSpan.Zero,
                StartupStagger = TimeSpan.Zero,
                AttentionInterval = TimeSpan.FromHours(1),
                RetryDelays = []
            });
        var released = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.MonitorReleasedForTests += id => released.TrySetResult(id);
        await engine.StartMonitoringAsync();
        var token = await store.Entered.Task.WaitAsync(DeadlockGuard);

        service.Servers.Clear();
        service.RaiseChanged();
        await WaitForStoreAsync(states, () => states.GetAll().All(s => s.ServerId != server.Id));

        Assert.False(released.Task.IsCompleted);  // the loop is still inside the collection
        Assert.Null(Record.Exception(() => token.WaitHandle));

        store.Release.TrySetResult();

        Assert.Equal(server.Id, await released.Task.WaitAsync(DeadlockGuard));
        Assert.Throws<ObjectDisposedException>(() => token.WaitHandle);
    }

    [Fact]
    public async Task StopWhoseDrainTimesOut_ReleasesAMonitorOnlyOnceItsLoopEnds()
    {
        // Stop waits 5 s for the loops to unwind. It used to dispose every monitor after that wait even when it had
        // timed out, while a loop could still be reading its token source.
        var server = TestData.LinuxServer();
        var service = new FakeServerService();
        service.Servers.Add(server);
        var store = new HoldingMetricsStore();
        var time = new TimerRecordingTimeProvider();
        await using var engine = new MonitoringEngine(
            service, store, new ServerMonitoringStateStore(), NullLogger<MonitoringEngine>.Instance, time, new MonitoringOptions
            {
                InitialDelay = TimeSpan.Zero,
                StartupStagger = TimeSpan.Zero,
                AttentionInterval = TimeSpan.FromHours(1),
                RetryDelays = []
            });
        var released = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.MonitorReleasedForTests += id => released.TrySetResult(id);
        await engine.StartMonitoringAsync();
        var token = await store.Entered.Task.WaitAsync(DeadlockGuard);

        var stop = engine.StopMonitoringAsync();
        await time.TimerCreatedAsync(TimeSpan.FromSeconds(5)).WaitAsync(DeadlockGuard); // the bounded drain
        time.Advance(TimeSpan.FromSeconds(5));
        await stop.WaitAsync(DeadlockGuard);

        Assert.False(released.Task.IsCompleted);  // the collection ignored the cancellation and is still running
        Assert.Null(Record.Exception(() => token.WaitHandle));

        store.Release.TrySetResult();

        Assert.Equal(server.Id, await released.Task.WaitAsync(DeadlockGuard));
        Assert.Throws<ObjectDisposedException>(() => token.WaitHandle);
    }

    private static async Task<Harness> StartAsync(MonitoringOptions options, params Server[] servers)
    {
        var service = new FakeServerService();
        service.Servers.AddRange(servers);
        var store = new ScriptedMetricsStore();
        var state = new ServerMonitoringStateStore();
        var time = new TimerRecordingTimeProvider();
        var engine = new MonitoringEngine(
            service, store, state, NullLogger<MonitoringEngine>.Instance, time, options);
        await engine.StartMonitoringAsync();
        return new Harness(engine, service, store, state, time);
    }

    /// <summary>
    /// Deadlock guard only: waits below are released by engine events (state changes, timer registration),
    /// never by elapsed time, so a working engine never reaches it, however slow the runner.
    /// </summary>
    private static readonly TimeSpan DeadlockGuard = TimeSpan.FromSeconds(30);

    /// <summary>Completes when the server's state satisfies <paramref name="condition"/>, observed through the store's
    /// own change event (and the current value, so an already-true condition completes at once).</summary>
    private static async Task WaitForStateAsync(
        ServerMonitoringStateStore states,
        Guid serverId,
        Func<ServerMonitoringState, bool> condition)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, Guid changed)
        {
            if (changed == serverId && states.TryGet(serverId, out var state) && condition(state))
            {
                reached.TrySetResult();
            }
        }

        states.StateChanged += OnChanged;
        try
        {
            if (states.TryGet(serverId, out var current) && condition(current))
            {
                reached.TrySetResult();
            }

            await reached.Task.WaitAsync(DeadlockGuard);
        }
        finally
        {
            states.StateChanged -= OnChanged;
        }
    }

    /// <summary>Completes when <paramref name="condition"/> holds, re-checked on every state-store change event
    /// (monitors are added, updated and removed through the store), plus once up front.</summary>
    private static async Task WaitForStoreAsync(ServerMonitoringStateStore states, Func<bool> condition)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, Guid changed)
        {
            if (condition())
            {
                reached.TrySetResult();
            }
        }

        states.StateChanged += OnChanged;
        try
        {
            if (condition())
            {
                reached.TrySetResult();
            }

            await reached.Task.WaitAsync(DeadlockGuard);
        }
        finally
        {
            states.StateChanged -= OnChanged;
        }
    }

    private sealed record Harness(
        MonitoringEngine Engine,
        FakeServerService Service,
        ScriptedMetricsStore Store,
        ServerMonitoringStateStore State,
        TimerRecordingTimeProvider Time) : IAsyncDisposable
    {
        // Deadlock guard only: the engine's 5 s stop drain runs on the never-advanced fake clock, so a loop that stopped
        // observing cancellation would otherwise hang the whole run instead of failing this test by name.
        public ValueTask DisposeAsync() => new(Engine.DisposeAsync().AsTask().WaitAsync(DeadlockGuard));
    }

    private sealed class CancellationAwareMetricsStore : IServerMetricsStore
    {
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Cancelled { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ServerMetricsSnapshot? GetLastSnapshot(Guid serverId) => null;

        public async Task<ServerMetricsCollectionResult> RefreshAsync(
            Server server,
            CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                throw new InvalidOperationException("The scheduled collection should be cancelled.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Cancelled.TrySetResult();
                throw;
            }
        }

        public void Remove(Guid serverId) { }
    }

    /// <summary>Hands the test the collection's token, then holds the collection open, ignoring cancellation, until
    /// <see cref="Release"/> completes.</summary>
    private sealed class HoldingMetricsStore : IServerMetricsStore
    {
        public TaskCompletionSource<CancellationToken> Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ServerMetricsSnapshot? GetLastSnapshot(Guid serverId) => null;

        public async Task<ServerMetricsCollectionResult> RefreshAsync(
            Server server,
            CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult(cancellationToken);
            await Release.Task;
            return TestData.Success(TestData.Snapshot(server.Id, cpu: 5));
        }

        public void Remove(Guid serverId) { }
    }
}
