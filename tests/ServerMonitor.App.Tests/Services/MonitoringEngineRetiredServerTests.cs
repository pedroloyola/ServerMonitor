using Microsoft.Extensions.Logging.Abstractions;
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Fakes;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Monitoring;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// SVA-17: a collection that finishes after its server was removed (or stopped being monitored) must not bring the
/// server's state back, record history or feed the alert coordinator. Each test holds a collection open, changes the
/// server list underneath it, then lets the late result arrive.
/// </summary>
public sealed class MonitoringEngineRetiredServerTests
{
    /// <summary>Deadlock guard only: every wait is released by an engine or store event, never by elapsed time.</summary>
    private static readonly TimeSpan DeadlockGuard = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task RemovedMidCollection_LateSuccess_LeavesNoStateAndNoHistory()
    {
        await using var h = await StartAsync(TestData.LinuxServer());
        var held = h.HoldNextCollection(s => TestData.Success(TestData.Snapshot(s.Id, cpu: 5)));

        var manual = h.Engine.RefreshNowAsync(h.Server.Id);
        Assert.True(await held.Collecting.WaitAsync(DeadlockGuard));
        await h.ChangeServersAndWaitForStateGoneAsync(servers => servers.Clear());

        held.Proceed.Release();
        await manual.WaitAsync(DeadlockGuard);
        await h.Engine.StopMonitoringAsync().WaitAsync(DeadlockGuard);

        Assert.False(h.State.TryGet(h.Server.Id, out var state), $"state came back: {state}");
        Assert.Empty(h.Observer.Completions);
    }

    [Fact]
    public async Task RemovedMidCollection_LateCancelledFailure_LeavesNoState()
    {
        await using var h = await StartAsync(TestData.LinuxServer());
        var held = h.HoldNextCollection(_ => TestData.Failure(MetricsCollectionErrorCode.Cancelled));

        var manual = h.Engine.RefreshNowAsync(h.Server.Id);
        Assert.True(await held.Collecting.WaitAsync(DeadlockGuard));
        await h.ChangeServersAndWaitForStateGoneAsync(servers => servers.Clear());

        held.Proceed.Release();
        await manual.WaitAsync(DeadlockGuard);
        await h.Engine.StopMonitoringAsync().WaitAsync(DeadlockGuard);

        Assert.False(h.State.TryGet(h.Server.Id, out var state), $"state came back: {state}");
        Assert.Empty(h.Observer.Completions);
    }

    [Fact]
    public async Task OperatingSystemSetToUnknownMidCollection_LateSuccess_LeavesNoState()
    {
        await using var h = await StartAsync(TestData.LinuxServer());
        var held = h.HoldNextCollection(s => TestData.Success(TestData.Snapshot(s.Id, cpu: 5)));

        var manual = h.Engine.RefreshNowAsync(h.Server.Id);
        Assert.True(await held.Collecting.WaitAsync(DeadlockGuard));
        await h.ChangeServersAndWaitForStateGoneAsync(
            servers => servers[0] = servers[0] with { OperatingSystem = ServerOperatingSystem.Unknown });

        held.Proceed.Release();
        await manual.WaitAsync(DeadlockGuard);
        await h.Engine.StopMonitoringAsync().WaitAsync(DeadlockGuard);

        Assert.False(h.State.TryGet(h.Server.Id, out var state), $"state came back: {state}");
    }

    [Fact]
    public async Task OneOffRefresh_ServerRemovedMidCollection_LeavesNoState()
    {
        // An Unknown-OS server has no monitor: its refresh is a one-off the reconcile never cancels.
        await using var h = await StartAsync(TestData.LinuxServer(os: ServerOperatingSystem.Unknown));
        var held = h.HoldNextCollection(s => TestData.Success(TestData.Snapshot(s.Id, cpu: 5)));

        // The one-off collects on the caller's thread: start it on its own so the test can go on.
        var manual = Task.Run(() => h.Engine.RefreshNowAsync(h.Server.Id));
        Assert.True(await held.Collecting.WaitAsync(DeadlockGuard));
        await h.ChangeServersAndWaitForStateGoneAsync(servers => servers.Clear());

        held.Proceed.Release();
        await manual.WaitAsync(DeadlockGuard);
        await h.Engine.StopMonitoringAsync().WaitAsync(DeadlockGuard);

        Assert.False(h.State.TryGet(h.Server.Id, out var state), $"state came back: {state}");
        Assert.Empty(h.Observer.Completions);
    }

    [Fact]
    public async Task OneOffRefresh_ThenServerRemoved_StateIsCleared()
    {
        await using var h = await StartAsync(TestData.LinuxServer(os: ServerOperatingSystem.Unknown));
        var result = await h.Engine.RefreshNowAsync(h.Server.Id).WaitAsync(DeadlockGuard);
        Assert.True(result.IsSuccess);
        Assert.True(h.State.TryGet(h.Server.Id, out _));

        await h.ChangeServersAndWaitForStateGoneAsync(servers => servers.Clear());

        Assert.Empty(h.State.GetAll());
    }

    [Fact]
    public async Task RemovedMidCollection_LateSuccess_AlertCoordinatorTracksNothing()
    {
        await using var h = await StartAsync(TestData.LinuxServer());
        await using var coordinator = new ServerAlertCoordinator(
            h.State,
            h.Service,
            new AlwaysEnabledNotificationSettings(),
            new SilentNotificationService(),
            new FakeLocalizationService(),
            new FakeAlertStateStore(),
            NullLogger<ServerAlertCoordinator>.Instance);
        await coordinator.StartAsync(CancellationToken.None);
        Assert.Equal(1, coordinator.GetTrackedStateCounts().Baselines);
        var held = h.HoldNextCollection(s => TestData.Success(TestData.Snapshot(s.Id, cpu: 5)));

        var manual = h.Engine.RefreshNowAsync(h.Server.Id);
        Assert.True(await held.Collecting.WaitAsync(DeadlockGuard));
        await h.ChangeServersAndWaitForStateGoneAsync(servers => servers.Clear());

        held.Proceed.Release();
        await manual.WaitAsync(DeadlockGuard);
        await h.Engine.StopMonitoringAsync().WaitAsync(DeadlockGuard);

        Assert.Equal((0, 0, 0), coordinator.GetTrackedStateCounts());
        await coordinator.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task StopThenStart_LateResultOfTheStoppedLoop_DoesNotOverwriteTheNewMonitor()
    {
        await using var h = await StartAsync(TestData.LinuxServer());
        var held = h.HoldNextCollection(s => TestData.Success(TestData.Snapshot(s.Id, cpu: 5)));

        var manual = h.Engine.RefreshNowAsync(h.Server.Id);
        Assert.True(await held.Collecting.WaitAsync(DeadlockGuard));
        var stop = h.Engine.StopMonitoringAsync(); // drains on the fake clock: waits for the held loop
        await h.Engine.StartMonitoringAsync().WaitAsync(DeadlockGuard); // a new monitor, a new generation

        held.Proceed.Release();
        await manual.WaitAsync(DeadlockGuard);
        await stop.WaitAsync(DeadlockGuard);

        Assert.True(h.State.TryGet(h.Server.Id, out var state));
        Assert.Null(state.LastSuccessAt);
        Assert.False(state.IsRefreshing);
        Assert.Empty(h.Observer.Completions);
    }

    [Fact]
    public async Task AddRefreshRemove_ThousandTimes_LeavesNoStatesOrGenerations()
    {
        await using var h = await StartAsync(TestData.LinuxServer());
        await h.ChangeServersAndWaitForStateGoneAsync(servers => servers.Clear());

        for (var cycle = 0; cycle < 1000; cycle++)
        {
            var server = TestData.LinuxServer(os: ServerOperatingSystem.Unknown);
            h.Service.Servers.Add(server);
            Assert.True((await h.Engine.RefreshNowAsync(server.Id).WaitAsync(DeadlockGuard)).IsSuccess);
            await h.ChangeServersAndWaitForStateGoneAsync(servers => servers.Clear(), server.Id);
        }

        Assert.Empty(h.State.GetAll());
        Assert.Equal(0, h.State.GenerationCountForTests);
    }

    private static async Task<Harness> StartAsync(Server server)
    {
        var service = new FakeServerService();
        service.Servers.Add(server);
        var store = new ScriptedMetricsStore();
        var state = new ServerMonitoringStateStore();
        var observer = new RecordingObserver();
        var engine = new MonitoringEngine(
            service,
            store,
            state,
            NullLogger<MonitoringEngine>.Instance,
            new TimerRecordingTimeProvider(),
            new MonitoringOptions
            {
                InitialDelay = TimeSpan.FromHours(1),
                StartupStagger = TimeSpan.Zero,
                AttentionInterval = TimeSpan.FromHours(1),
                RetryDelays = []
            },
            observer);
        await engine.StartMonitoringAsync();
        return new Harness(server, engine, service, store, state, observer);
    }

    private sealed record Harness(
        Server Server,
        MonitoringEngine Engine,
        FakeServerService Service,
        ScriptedMetricsStore Store,
        ServerMonitoringStateStore State,
        RecordingObserver Observer) : IAsyncDisposable
    {
        /// <summary>The next collection signals <see cref="HeldCollection.Collecting"/>, then waits for
        /// <see cref="HeldCollection.Proceed"/> before returning <paramref name="result"/>.</summary>
        public HeldCollection HoldNextCollection(Func<Server, ServerMetricsCollectionResult> result)
        {
            var held = new HeldCollection();
            Store.ResultFactory = (server, _) =>
            {
                held.Collecting.Release();
                held.Proceed.Wait(DeadlockGuard);
                return result(server);
            };
            return held;
        }

        /// <summary>Changes the configured servers and waits, through the store's own change event, until the
        /// engine's reconcile has cleared the server's state.</summary>
        public async Task ChangeServersAndWaitForStateGoneAsync(Action<List<Server>> change, Guid? serverId = null)
        {
            var id = serverId ?? Server.Id;
            var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnChanged(object? sender, Guid changed)
            {
                if (changed == id && !State.TryGet(id, out _))
                {
                    gone.TrySetResult();
                }
            }

            State.StateChanged += OnChanged;
            try
            {
                change(Service.Servers);
                Service.RaiseChanged();
                await gone.Task.WaitAsync(DeadlockGuard);
            }
            finally
            {
                State.StateChanged -= OnChanged;
            }
        }

        public ValueTask DisposeAsync() => new(Engine.DisposeAsync().AsTask().WaitAsync(DeadlockGuard));
    }

    private sealed class HeldCollection
    {
        public SemaphoreSlim Collecting { get; } = new(0);

        public SemaphoreSlim Proceed { get; } = new(0);
    }

    private sealed class RecordingObserver : IMonitoringCycleObserver
    {
        private readonly object _sync = new();
        private readonly List<MonitoringCycleCompletion> _completions = [];

        public IReadOnlyList<MonitoringCycleCompletion> Completions
        {
            get { lock (_sync) { return _completions.ToList(); } }
        }

        public void OnCycleCompleted(MonitoringCycleCompletion completion)
        {
            lock (_sync)
            {
                _completions.Add(completion);
            }
        }
    }

    private sealed class AlwaysEnabledNotificationSettings : INotificationSettingsService
    {
        public event EventHandler? NotificationsEnabledChanged { add { } remove { } }

        public bool NotificationsEnabled => true;

        public void SetNotificationsEnabled(bool enabled) { }
    }

    private sealed class SilentNotificationService : IUserNotificationService
    {
        public Task<bool> ShowAsync(UserNotification notification, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }
}
