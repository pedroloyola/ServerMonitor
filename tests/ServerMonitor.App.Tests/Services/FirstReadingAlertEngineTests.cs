using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Fakes;
using ServerMonitor.Core.Alerts;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Monitoring;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// SVA-16 through the real <see cref="MonitoringEngine"/> and <see cref="ServerMonitoringStateStore"/>, in the
/// production start order (coordinator first): the engine's second consecutive failed cycle reaches the coordinator
/// as a state change of its own (Offline stays Offline, only ConsecutiveFailures moves), and that is what alerts.
/// </summary>
public sealed class FirstReadingAlertEngineTests
{
    /// <summary>Deadlock guard only: every wait is released by an engine, store or coordinator event.</summary>
    private static readonly TimeSpan DeadlockGuard = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task FirstCycleFails_NothingAlerts_SecondConsecutiveFailure_AlertsOnce()
    {
        await using var h = await StartAsync(_ => TestData.Failure(MetricsCollectionErrorCode.TimedOut));

        await h.RefreshAsync();
        Assert.Equal((ServerHealth.Offline, 1), h.Current());
        Assert.Empty(h.Notifications.Items);

        await h.RefreshAsync();
        Assert.Equal((ServerHealth.Offline, 2), h.Current());
        Assert.Equal(ServerAlertCategory.Offline, Assert.Single(h.Notifications.Items).Category);

        await h.RefreshAsync();
        await h.RefreshAsync();
        Assert.Single(h.Notifications.Items);
        Assert.Equal(ServerHealth.Offline, Assert.Single(h.AlertState.Problems).Health);
    }

    [Fact]
    public async Task FirstCycleFails_ThenSucceeds_NoToastAndNoRecovery()
    {
        var calls = 0;
        await using var h = await StartAsync(server => Interlocked.Increment(ref calls) == 1
            ? TestData.Failure(MetricsCollectionErrorCode.TimedOut)
            : TestData.Success(TestData.Snapshot(server.Id, cpu: 10, memoryPercent: 20, diskPercent: 30)));

        await h.RefreshAsync();
        await h.RefreshAsync();

        Assert.Equal((ServerHealth.Healthy, 0), h.Current());
        Assert.Empty(h.Notifications.Items);
        Assert.Empty(h.AlertState.Problems);
    }

    private static async Task<Harness> StartAsync(Func<Server, ServerMetricsCollectionResult> result)
    {
        var server = TestData.LinuxServer();
        var service = new FakeServerService();
        service.Servers.Add(server);
        var metrics = new ScriptedMetricsStore { ResultFactory = (s, _) => result(s) };
        var state = new ServerMonitoringStateStore();
        var notifications = new RecordingNotifications();
        var alertState = new FakeAlertStateStore();
        var coordinator = new ServerAlertCoordinator(
            state,
            service,
            new EnabledNotificationSettings(),
            notifications,
            new FakeLocalizationService(),
            alertState,
            NullLogger<ServerAlertCoordinator>.Instance);
        var engine = new MonitoringEngine(
            service,
            metrics,
            state,
            NullLogger<MonitoringEngine>.Instance,
            new TimerRecordingTimeProvider(),
            new MonitoringOptions
            {
                InitialDelay = TimeSpan.FromHours(1),
                StartupStagger = TimeSpan.Zero,
                AttentionInterval = TimeSpan.FromHours(1),
                RetryDelays = []
            });
        await coordinator.StartAsync(CancellationToken.None);  // production order: the coordinator first
        await engine.StartMonitoringAsync();
        return new Harness(server, engine, state, coordinator, notifications, alertState);
    }

    private sealed record Harness(
        Server Server,
        MonitoringEngine Engine,
        ServerMonitoringStateStore State,
        ServerAlertCoordinator Coordinator,
        RecordingNotifications Notifications,
        FakeAlertStateStore AlertState) : IAsyncDisposable
    {
        /// <summary>One real monitoring cycle; its state change is applied before the call returns, then the
        /// coordinator's queue is drained.</summary>
        public async Task RefreshAsync()
        {
            await Engine.RefreshNowAsync(Server.Id).WaitAsync(DeadlockGuard);
            await Coordinator.FlushAsync().WaitAsync(DeadlockGuard);
        }

        public (ServerHealth Health, int ConsecutiveFailures) Current()
        {
            var state = State.Get(Server.Id);
            return (state.Health, state.ConsecutiveFailures);
        }

        public async ValueTask DisposeAsync()
        {
            await Engine.DisposeAsync().AsTask().WaitAsync(DeadlockGuard);
            await Coordinator.DisposeAsync();
        }
    }

    private sealed class EnabledNotificationSettings : INotificationSettingsService
    {
        public event EventHandler? NotificationsEnabledChanged { add { } remove { } }

        public bool NotificationsEnabled => true;

        public void SetNotificationsEnabled(bool enabled) { }
    }

    private sealed class RecordingNotifications : IUserNotificationService
    {
        private readonly ConcurrentQueue<UserNotification> _items = new();

        public IReadOnlyList<UserNotification> Items => _items.ToArray();

        public Task<bool> ShowAsync(UserNotification notification, CancellationToken cancellationToken = default)
        {
            _items.Enqueue(notification);
            return Task.FromResult(true);
        }
    }
}
