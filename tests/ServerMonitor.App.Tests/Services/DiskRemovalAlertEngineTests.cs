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
/// SVA-71 PR 2 through the real <see cref="ServerMetricsStore"/>, <see cref="MonitoringEngine"/> and
/// <see cref="ServerAlertCoordinator"/>, with health read from the fullest disk (the switch PR 3 turns on): a disk
/// that left the state is not "back to normal", and a problem alert is never silenced.
/// </summary>
public sealed class DiskRemovalAlertEngineTests
{
    private static readonly TimeSpan DeadlockGuard = TimeSpan.FromSeconds(30);

    private static ServerDiskUsage Disk(string path, double percent) =>
        new(path, 1000, (long)(percent * 10), percent, IsSystemDisk: path == "/");

    private static ServerMetricsCollectionResult Reading(Server server, double cpu, params ServerDiskUsage[] disks) =>
        TestData.Success(TestData.Snapshot(server.Id, cpu: cpu, memoryPercent: 20, diskPercent: 40, diskUsed: 400, diskTotal: 1000) with
        {
            Disks = disks,
            DiskListStatus = DiskListStatus.Complete
        });

    [Fact]
    public async Task A_critical_disk_that_leaves_a_complete_list_recovers_silently()
    {
        await using var h = await StartAsync(DiskHealthSource.FullestDisk);

        await h.RefreshAsync(server => Reading(server, 10, Disk("/", 40), Disk("/srv", 97)));
        Assert.Equal(ServerHealth.Critical, h.Health());

        await h.RefreshAsync(server => Reading(server, 10, Disk("/", 40)));

        Assert.Equal(ServerHealth.Healthy, h.Health());
        Assert.DoesNotContain(h.Notifications.Items, item => item.Category == ServerAlertCategory.Recovery);
    }

    [Fact]
    public async Task A_critical_disk_that_frees_up_still_says_back_to_normal()
    {
        await using var h = await StartAsync(DiskHealthSource.FullestDisk);

        await h.RefreshAsync(server => Reading(server, 10, Disk("/", 40), Disk("/srv", 97)));
        await h.RefreshAsync(server => Reading(server, 10, Disk("/", 40), Disk("/srv", 50)));

        Assert.Equal(ServerHealth.Healthy, h.Health());
        Assert.Equal(ServerAlertCategory.Recovery, h.Notifications.Items[^1].Category);
    }

    [Fact]
    public async Task A_disk_removed_while_the_cpu_turns_critical_still_alerts()
    {
        await using var h = await StartAsync(DiskHealthSource.FullestDisk);

        await h.RefreshAsync(server => Reading(server, 10, Disk("/", 40), Disk("/srv", 85)));
        Assert.Equal(ServerHealth.Warning, h.Health());

        await h.RefreshAsync(server => Reading(server, 99, Disk("/", 40)));

        Assert.Equal(ServerHealth.Critical, h.Health());
        Assert.Equal(ServerAlertCategory.Critical, h.Notifications.Items[^1].Category);
    }

    [Fact]
    public async Task After_a_silent_recovery_the_next_problem_alerts_again()
    {
        await using var h = await StartAsync(DiskHealthSource.FullestDisk);

        await h.RefreshAsync(server => Reading(server, 10, Disk("/", 40), Disk("/srv", 97)));
        await h.RefreshAsync(server => Reading(server, 10, Disk("/", 40)));
        var before = h.Notifications.Items.Count;

        // The baseline moved on to Healthy: a new problem is judged from there (a Warning, outside any cooldown).
        await h.RefreshAsync(server => Reading(server, 85, Disk("/", 40)));

        Assert.Equal(before + 1, h.Notifications.Items.Count);
        Assert.Equal(ServerAlertCategory.Warning, h.Notifications.Items[^1].Category);
    }

    [Fact]
    public async Task With_the_system_disk_source_nothing_changes()
    {
        await using var h = await StartAsync(DiskHealthSource.SystemDisk);

        await h.RefreshAsync(server => Reading(server, 10, Disk("/", 40), Disk("/srv", 97)));
        await h.RefreshAsync(server => Reading(server, 10, Disk("/", 40)));

        Assert.Equal(ServerHealth.Healthy, h.Health());
        Assert.Empty(h.Notifications.Items);
    }

    private static async Task<Harness> StartAsync(DiskHealthSource source)
    {
        var server = TestData.LinuxServer();
        var service = new FakeServerService();
        service.Servers.Add(server);
        var collector = new FakeMetricsCollector();
        var metrics = new ServerMetricsStore(collector);
        var state = new ServerMonitoringStateStore();
        var notifications = new RecordingNotifications();
        var coordinator = new ServerAlertCoordinator(
            state,
            service,
            new EnabledNotificationSettings(),
            notifications,
            new FakeLocalizationService(),
            new FakeAlertStateStore(),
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
                RetryDelays = [],
                DiskHealth = source
            });
        await coordinator.StartAsync(CancellationToken.None);  // production order: the coordinator first
        await engine.StartMonitoringAsync();
        return new Harness(server, collector, engine, state, coordinator, notifications);
    }

    private sealed record Harness(
        Server Server,
        FakeMetricsCollector Collector,
        MonitoringEngine Engine,
        ServerMonitoringStateStore State,
        ServerAlertCoordinator Coordinator,
        RecordingNotifications Notifications) : IAsyncDisposable
    {
        /// <summary>One real monitoring cycle with this reading; the coordinator's queue is drained after it.</summary>
        public async Task RefreshAsync(Func<Server, ServerMetricsCollectionResult> reading)
        {
            Collector.ResultFactory = reading;
            await Engine.RefreshNowAsync(Server.Id).WaitAsync(DeadlockGuard);
            await Coordinator.FlushAsync().WaitAsync(DeadlockGuard);
        }

        public ServerHealth Health() => State.Get(Server.Id).Health;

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
