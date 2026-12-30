using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Fakes;
using ServerMonitor.App.ViewModels;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.History;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Monitoring;
using ServerMonitor.WidgetContract;

namespace ServerMonitor.App.Tests.ViewModels;

/// <summary>
/// SVA-71: every reader of the disk value (the card, its row, compact mode, the detail page and its legend, the
/// overview's priority problem, the widget and the history page's "Atual") reads the one <see cref="DiskReadings.Effective"/>
/// and shows the fullest disk exactly as it would show a system disk with that disk's values. Only the detail page also
/// says which disk it is. Synthetic data only.
/// </summary>
public sealed class DiskReaderTests
{
    private const long Gib = 1024L * 1024 * 1024;

    // "/" at 40 % (40 of 100 GiB) and "/data" at 95 % (380 of 400 GiB): above the default disk critical limit (90 %).
    private static readonly ServerDiskUsage SystemDisk = new("/", 100 * Gib, 40 * Gib, 40, true);
    private static readonly ServerDiskUsage DataDisk = new("/data", 400 * Gib, 380 * Gib, 95, false);

    private static ServerMetricsSnapshot Snapshot(
        double? percent, long? used, long? total, IReadOnlyList<ServerDiskUsage>? disks = null) => new()
    {
        ServerId = Guid.NewGuid(),
        CollectedAt = Ui4TestKit.Now.AddSeconds(-8),
        CpuUsagePercent = 10,
        MemoryUsagePercent = 20,
        DiskUsagePercent = percent,
        DiskUsedBytes = used,
        DiskTotalBytes = total,
        Disks = disks
    };

    // The snapshot the collectors produce: the system disk's own fields and the list with a fuller disk.
    private static ServerMetricsSnapshot WithFullerDisk() => Snapshot(40, 40 * Gib, 100 * Gib, [SystemDisk, DataDisk]);

    // A server without a list: the system disk alone.
    private static ServerMetricsSnapshot SystemDiskOnly() => Snapshot(40, 40 * Gib, 100 * Gib);

    // A system disk that had "/data"'s values: what each reader must show for the fullest disk.
    private static ServerMetricsSnapshot AsIfTheSystemDiskWereData() => Snapshot(95, 380 * Gib, 400 * Gib);

    private sealed record Shown(
        string? CardDisplay,
        double CardValue,
        bool CardHasPercent,
        string RowDisplay,
        double RowValue,
        ServerHealth RowSeverity,
        string CompactText,
        double CompactBar,
        string DetailDisplay,
        string? DetailLegend,
        string DetailAccessibleName,
        PriorityMetric? PriorityMetric,
        double? PriorityPercent);

    [Fact]
    public async Task Every_screen_shows_the_fullest_disk_with_its_own_bytes()
    {
        var shown = await ShownAsync(WithFullerDisk());

        var alone = await ShownAsync(AsIfTheSystemDiskWereData());
        Assert.Equal(alone with { DetailLegend = alone.DetailLegend + " · data", DetailAccessibleName = alone.DetailAccessibleName + ", data, /data" }, shown);
        Assert.NotEqual(await ShownAsync(SystemDiskOnly()), shown);
        Assert.Equal(95, shown.CardValue);
        Assert.Equal(95, shown.RowValue);
        Assert.Equal(95, shown.CompactBar);
        Assert.Equal(ServerHealth.Critical, shown.RowSeverity);
        Assert.Equal(PriorityMetric.Disk, shown.PriorityMetric);
        Assert.Equal(95, shown.PriorityPercent);
    }

    [Fact]
    public async Task Without_a_list_every_screen_shows_the_system_disk()
    {
        var shown = await ShownAsync(SystemDiskOnly());

        Assert.Equal(40, shown.CardValue);
        Assert.Equal(40, shown.RowValue);
        Assert.Equal(40, shown.CompactBar);
        Assert.Null(shown.PriorityMetric);
    }

    [Fact]
    public async Task A_bytes_only_reading_still_shows_its_bytes()
    {
        var shown = await ShownAsync(Snapshot(null, 40 * Gib, 100 * Gib));

        Assert.False(shown.CardHasPercent);
        Assert.NotNull(shown.CardDisplay);
    }

    [Fact]
    public void The_widget_shows_the_fullest_disk_percent_bytes_and_attention()
    {
        var shown = Widget(WithFullerDisk());

        Assert.Equal(Widget(AsIfTheSystemDiskWereData()), shown);
        Assert.Equal(95, shown.Percent);
        Assert.Equal(WidgetAttentionMetrics.Disk, shown.Attention);
        Assert.Null(Widget(SystemDiskOnly()).Attention);
    }

    [Fact]
    public void The_history_current_disk_is_the_fullest()
    {
        Assert.Equal("95", HistoryCurrent(WithFullerDisk()));
        Assert.Equal(HistoryCurrent(AsIfTheSystemDiskWereData()), HistoryCurrent(WithFullerDisk()));
    }

    // The card, its row, compact mode, the detail page and the overview's priority problem, over the REAL dashboard.
    private static async Task<Shown> ShownAsync(ServerMetricsSnapshot snapshot)
    {
        var fleet = new Ui4TestKit.Fleet().Add("nas", ServerHealth.Warning, 10, 20, 40);
        var kit = Ui4TestKit.Create(fleet, new ResWLocalizationService("pt-PT"));
        kit.Metrics.Snapshots[fleet.IdOf("nas")] = snapshot with { ServerId = fleet.IdOf("nas") };
        await kit.Dashboard.LoadAsync();

        var card = kit.Dashboard.VisibleServers.Single();
        using var row = new ServerDirectoryRowViewModel(card, kit.Localization, _ => { }, kit.Dashboard.Thresholds);
        using var compact = new CompactServerRowViewModel(card, kit.Localization, kit.Dashboard.Thresholds);
        using var detail = new ServerDetailViewModel(
            kit.Dashboard, kit.Navigation, kit.Localization, null, null, null,
            new PresentationClock(new FakeTimeProvider(Ui4TestKit.Now)));
        detail.Load(card.Server.Id, ServerDetailOrigin.Overview);

        return new Shown(
            card.DiskUsageDisplay,
            card.DiskUsageValue,
            card.HasDiskPercent,
            row.DiskDisplay,
            row.DiskValue,
            row.DiskSeverity,
            compact.DiskText,
            compact.DiskBarValue,
            detail.DiskDisplay,
            detail.DiskLegend,
            detail.DiskAccessibleName,
            kit.Dashboard.PriorityProblem?.Metric,
            kit.Dashboard.PriorityProblem?.Percent);
    }

    private sealed record WidgetDisk(double? Percent, double? UsedGb, double? TotalGb, string? Attention);

    private static WidgetDisk Widget(ServerMetricsSnapshot snapshot)
    {
        var server = new Server { Id = Guid.NewGuid(), Name = "nas", Host = "nas.local", Username = "qa" };
        var state = new ServerMonitoringState { ServerId = server.Id, Health = ServerHealth.Warning, LastSuccessAt = Ui4TestKit.Now };
        var result = WidgetSnapshotMapper.Map([server], _ => state, _ => snapshot, MonitoringThresholds.Default, Ui4TestKit.Now);
        var shown = Assert.Single(result.Servers);
        return new WidgetDisk(shown.DiskUsagePercent, shown.DiskUsedGb, shown.DiskTotalGb, shown.AttentionMetric);
    }

    private static string HistoryCurrent(ServerMetricsSnapshot snapshot)
    {
        var serverId = Guid.NewGuid();
        var metrics = new FakeServerMetricsStore { InitialSnapshot = snapshot with { ServerId = serverId, CollectedAt = DateTimeOffset.UtcNow } };
        var states = new ServerMonitoringStateStore();
        states.Set(ServerMonitoringState.Initial(serverId) with { Health = ServerHealth.Healthy });
        var vm = new HistoryViewModel(
            new EmptyHistory(),
            metrics,
            states,
            new FakeServerService(),
            new FakeNavigationService(),
            new ResWLocalizationService("pt-PT"),
            NullLogger<HistoryViewModel>.Instance);
        vm.Load(serverId, "nas");
        return vm.DiskCurrentValue;
    }

    /// <summary>"Atual" never comes from the history query; a Release-safe empty one.</summary>
    private sealed class EmptyHistory : IServerHistoryQueryService
    {
        public bool IsAvailable => true;

        public Task<ServerHistoryResult> GetHistoryAsync(Guid serverId, HistoryTimeRange range, CancellationToken cancellationToken = default)
        {
            var end = DateTimeOffset.UtcNow;
            return Task.FromResult(ServerHistoryResult.Empty(serverId, range, end - range.ToDuration(), end));
        }
    }
}
