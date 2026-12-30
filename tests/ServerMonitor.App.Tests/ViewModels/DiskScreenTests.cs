using Microsoft.Extensions.Time.Testing;
using ServerMonitor.App.Qa;
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Fakes;
using ServerMonitor.App.ViewModels;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;

namespace ServerMonitor.App.Tests.ViewModels;

/// <summary>
/// SVA-71: what the detail page and the overview say about a server's disks, over the real dashboard and the real
/// Portuguese texts. Synthetic data only.
/// </summary>
public sealed class DiskScreenTests
{
    private const long Gib = 1024L * 1024 * 1024;
    private const string LongPath = "/srv/backups/projects/2026/photos-and-videos-from-every-computer/archive";

    private static ServerDiskUsage Disk(string path, double percent, bool held = false) =>
        new(path, 100 * Gib, (long)(percent * Gib), percent, path == "/") { IsHeld = held };

    private static ServerMetricsSnapshot Snapshot(double cpu, double? root, params ServerDiskUsage[]? disks) => new()
    {
        ServerId = Guid.NewGuid(),
        CollectedAt = Ui4TestKit.Now.AddSeconds(-8),
        CpuUsagePercent = cpu,
        MemoryUsagePercent = 20,
        DiskUsagePercent = root,
        DiskUsedBytes = root is { } percent ? (long)(percent * Gib) : null,
        DiskTotalBytes = root is null ? null : 100 * Gib,
        Disks = disks
    };

    private sealed class Screen : IDisposable
    {
        private readonly Ui5B2Tests.CultureScope _culture = new("pt-PT");

        public required Ui4TestKit.Harness Kit { get; init; }

        public required ServerDetailViewModel Detail { get; init; }

        public required Guid ServerId { get; init; }

        public static async Task<Screen> OpenAsync(ServerMetricsSnapshot snapshot, ServerHealth health = ServerHealth.Warning)
        {
            var fleet = new Ui4TestKit.Fleet().Add("nas", health, 10, 20, 40);
            var kit = Ui4TestKit.Create(fleet, new ResWLocalizationService("pt-PT"));
            var id = fleet.IdOf("nas");
            kit.Metrics.Snapshots[id] = snapshot with { ServerId = id };
            await kit.Dashboard.LoadAsync();
            var detail = new ServerDetailViewModel(
                kit.Dashboard, kit.Navigation, kit.Localization, null, null, null,
                new PresentationClock(new FakeTimeProvider(Ui4TestKit.Now)));
            var screen = new Screen { Kit = kit, Detail = detail, ServerId = id };
            detail.Load(id, ServerDetailOrigin.Overview);
            return screen;
        }

        /// <summary>A new reading of the same server, as the engine publishes it.</summary>
        public void Read(ServerMetricsSnapshot snapshot)
        {
            Kit.Metrics.Snapshots[ServerId] = snapshot with { ServerId = ServerId, CollectedAt = Ui4TestKit.Now.AddSeconds(-2) };
            Kit.States.Set(Kit.States.Get(ServerId) with { LastSuccessAt = Ui4TestKit.Now.AddSeconds(-2) });
            Detail.FlushPending();
        }

        public void Dispose()
        {
            Detail.Dispose();
            _culture.Dispose();
        }
    }

    [Fact]
    public async Task The_list_has_the_system_disk_first_and_the_others_by_path()
    {
        using var screen = await Screen.OpenAsync(Snapshot(10, 40, Disk("/srv/b", 20), Disk("/mnt/z", 85), Disk("/", 40), Disk("/srv/a", 30)));

        Assert.Equal(["/", "/mnt/z", "/srv/a", "/srv/b"], screen.Detail.Disks.Select(row => row.Path));
        Assert.Equal(["Disco do sistema", "z", "a", "b"], screen.Detail.Disks.Select(row => row.Name));
        Assert.Equal("O mais cheio de 4", screen.Detail.DiskFullestText);
        Assert.Equal("85 GB de 100 GB · z", screen.Detail.DiskLegend);
    }

    [Fact]
    public async Task One_disk_has_no_list_and_no_caption()
    {
        using var screen = await Screen.OpenAsync(Snapshot(10, 40, Disk("/", 40)));

        AssertAsBefore(screen.Detail);
        Assert.Equal("40%", screen.Detail.DiskDisplay);
    }

    [Fact]
    public async Task Without_a_list_the_card_shows_the_system_disk_without_the_caption()
    {
        using var screen = await Screen.OpenAsync(Snapshot(10, 40, null));

        AssertAsBefore(screen.Detail);
        Assert.Equal("40%", screen.Detail.DiskDisplay);
    }

    [Fact]
    public async Task Without_any_disk_reading_the_value_is_unknown()
    {
        using var screen = await Screen.OpenAsync(Snapshot(10, null, null));

        Assert.False(screen.Detail.HasDiskPercent);
        Assert.Equal("—", screen.Detail.DiskValueText);
        Assert.Null(screen.Detail.DiskLegend);
        Assert.Empty(screen.Detail.Disks);
    }

    private static void AssertAsBefore(ServerDetailViewModel detail)
    {
        Assert.False(detail.HasSeveralDisks);
        Assert.Empty(detail.DiskFullestText);
        Assert.Empty(detail.Disks);
        Assert.Equal("40 GB de 100 GB", detail.DiskLegend);
        Assert.Equal("Disco: 40%", detail.DiskAccessibleName);
    }

    [Fact]
    public async Task A_kept_disk_is_shown_and_counted_like_the_others()
    {
        using var kept = await Screen.OpenAsync(Snapshot(10, 40, Disk("/", 40), Disk("/srv", 85, held: true)));
        using var read = await Screen.OpenAsync(Snapshot(10, 40, Disk("/", 40), Disk("/srv", 85)));

        Assert.Equal("O mais cheio de 2", kept.Detail.DiskFullestText);
        Assert.Equal(read.Detail.DiskLegend, kept.Detail.DiskLegend);
        Assert.Equal(read.Detail.Disks.Select(row => row.AccessibleName), kept.Detail.Disks.Select(row => row.AccessibleName));
        Assert.Equal(read.Detail.Disks.Select(row => row.Severity), kept.Detail.Disks.Select(row => row.Severity));
    }

    [Fact]
    public async Task Two_disks_with_the_same_last_folder_are_named_by_their_full_path()
    {
        using var screen = await Screen.OpenAsync(Snapshot(10, 40, Disk("/", 40), Disk("/mnt/data", 50), Disk("/srv/data", 85)));

        Assert.Equal("85 GB de 100 GB · /srv/data", screen.Detail.DiskLegend);
        Assert.Equal("nas · /srv/data", screen.Kit.Dashboard.PriorityServerName);
        Assert.Equal("Disco: 85%, atenção, /srv/data", Cue(screen.Detail.DiskAccessibleName));

        // The row shows its path in the next column, so its name stays the folder.
        Assert.Equal(["Disco do sistema", "data", "data"], screen.Detail.Disks.Select(row => row.Name));
    }

    [Fact]
    public async Task A_long_path_is_whole_for_a_screen_reader()
    {
        using var screen = await Screen.OpenAsync(Snapshot(10, 40, Disk("/", 40), Disk(LongPath, 85)));

        Assert.EndsWith(", archive, " + LongPath, screen.Detail.DiskAccessibleName, StringComparison.Ordinal);
        Assert.Equal($"archive, {LongPath}, 85%, atenção, 85 GB de 100 GB", Cue(screen.Detail.Disks[1].AccessibleName));
        Assert.Equal("Disco do sistema, /, 40%, 40 GB de 100 GB", screen.Detail.Disks[0].AccessibleName);
    }

    // How the severity is joined to the percent is the existing rule for every metric, not this test's subject.
    private static string Cue(string name) => name.Replace("85% em atenção", "85%, atenção", StringComparison.Ordinal);

    [Fact]
    public async Task When_the_system_disk_is_the_fullest_the_card_names_it()
    {
        using var screen = await Screen.OpenAsync(Snapshot(10, 85, Disk("/", 85), Disk("/srv", 30)));

        Assert.Equal("85 GB de 100 GB · Disco do sistema", screen.Detail.DiskLegend);
        Assert.Equal("nas · Disco do sistema", screen.Kit.Dashboard.PriorityServerName);
    }

    [Fact]
    public async Task The_overview_names_the_disk_only_when_the_disk_is_the_problem()
    {
        using var cpu = await Screen.OpenAsync(Snapshot(88, 40, Disk("/", 40), Disk("/srv", 60)));
        using var single = await Screen.OpenAsync(Snapshot(10, 85, Disk("/", 85)));
        using var disk = await Screen.OpenAsync(Snapshot(10, 40, Disk("/", 40), Disk("/srv/storage", 85)));

        Assert.Equal(PriorityMetric.Cpu, cpu.Kit.Dashboard.PriorityProblem!.Metric);
        Assert.Equal("nas", cpu.Kit.Dashboard.PriorityServerName);
        Assert.Equal("nas", single.Kit.Dashboard.PriorityServerName);
        Assert.Equal("nas · storage", disk.Kit.Dashboard.PriorityServerName);
        Assert.Contains("nas · storage", disk.Kit.Dashboard.PriorityAutomationName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_row_has_its_own_severity()
    {
        using var screen = await Screen.OpenAsync(
            Snapshot(10, 40, Disk("/", 40), Disk("/a", 85), Disk("/b", 95)), ServerHealth.Critical);

        Assert.Equal([ServerHealth.Healthy, ServerHealth.Warning, ServerHealth.Critical], screen.Detail.Disks.Select(row => row.Severity));
    }

    [Fact]
    public async Task A_new_reading_updates_the_rows_in_place()
    {
        using var screen = await Screen.OpenAsync(Snapshot(10, 40, Disk("/", 40), Disk("/a", 50), Disk("/b", 60)));
        var before = screen.Detail.Disks.ToList();

        screen.Read(Snapshot(10, 40, Disk("/", 40), Disk("/a", 55), Disk("/b", 60)));

        Assert.Equal("55%", screen.Detail.Disks[1].PercentText);
        Assert.All(before.Zip(screen.Detail.Disks), pair => Assert.Same(pair.First, pair.Second));

        // The fullest disk is the same: the count and the list still follow a disk that left.
        screen.Read(Snapshot(10, 40, Disk("/", 40), Disk("/b", 60)));

        Assert.Equal(["/", "/b"], screen.Detail.Disks.Select(row => row.Path));
        Assert.Equal("O mais cheio de 2", screen.Detail.DiskFullestText);

        screen.Read(Snapshot(10, 40, Disk("/", 40)));

        Assert.False(screen.Detail.HasSeveralDisks);
        Assert.Empty(screen.Detail.Disks);
    }

    /// <summary>The QA catalogue has every agreed case, so each can be opened and seen.</summary>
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
