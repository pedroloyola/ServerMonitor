using ServerMonitor.Collectors.Linux;
using ServerMonitor.Collectors.Tests.Linux.Fakes;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;
using ServerMonitor.Infrastructure.Collectors.Linux;

namespace ServerMonitor.Collectors.Tests.Linux;

/// <summary>
/// SVA-71 PR 2: the snapshot says whether its disk list is complete. Only df's exit 0 with every row read and nothing
/// cut is complete; the host files a container runtime mounts into a container are not disks.
/// </summary>
public sealed class LinuxMetricsCollectorDiskStatusTests
{
    private const string Header = "Filesystem     Type     1-blocks         Used    Available Capacity Mounted on\n";

    private const string TwoDisks =
        Header +
        "/dev/sda1 ext4 21474836480 10000000000 11474836480 47% /\n" +
        "/dev/sdb1 xfs 4000000000000 3800000000000 200000000000 95% /srv\n";

    // df inside a Docker container: the overlay root is not a listed type; the runtime's bind-mounted host files are.
    private const string DockerContainer =
        Header +
        "/dev/nvme0n1p2 ext4 250000000000 120000000000 130000000000 48% /data\n" +
        "/dev/nvme0n1p2 ext4 250000000000 120000000000 130000000000 48% /etc/resolv.conf\n" +
        "/dev/nvme0n1p2 ext4 250000000000 120000000000 130000000000 48% /etc/hostname\n" +
        "/dev/nvme0n1p2 ext4 250000000000 120000000000 130000000000 48% /etc/hosts\n";

    private static readonly LinuxMetricsRawData BaseData = new()
    {
        FirstCpuStat = "cpu  100 0 0 800 0 0 0 0 0 0\n",
        SecondCpuStat = "cpu  150 0 0 850 0 0 0 0 0 0\n",
        MemInfo = "MemTotal: 16000000 kB\nMemAvailable: 10000000 kB\n",
        RootFileSystem = "Filesystem     1-blocks      Used   Available Capacity Mounted on\n" +
                         "overlay    21474836480 10737418240 10200547328      52% /\n",
        Hostname = "web-01\n"
    };

    private static async Task<ServerMetricsSnapshot> CollectAsync(LinuxMetricsRawData data)
    {
        var remote = new FakeLinuxMetricsRemoteSource
        {
            Result = new LinuxMetricsRemoteResult
            {
                ConnectionResult = new SshConnectionResult
                {
                    State = ServerConnectionState.Connected,
                    DetectedOperatingSystem = ServerOperatingSystem.Linux
                },
                Data = data
            }
        };
        var result = await new LinuxMetricsCollector(remote).CollectAsync(new Server
        {
            Id = Guid.NewGuid(),
            Name = "web-01",
            Host = "10.0.0.5",
            Port = 22,
            Username = "deploy",
            OperatingSystem = ServerOperatingSystem.Linux,
            AuthenticationMethod = AuthenticationMethod.Password
        });
        Assert.True(result.IsSuccess);
        return result.Snapshot!;
    }

    [Theory]
    [InlineData(DiskListStatus.Complete, DiskListStatus.Complete)]
    [InlineData(DiskListStatus.Partial, DiskListStatus.Partial)]
    [InlineData(DiskListStatus.NotRead, DiskListStatus.Partial)]
    public async Task A_list_keeps_df_s_own_status(DiskListStatus remote, DiskListStatus expected)
    {
        var snapshot = await CollectAsync(BaseData with { DiskList = TwoDisks, DiskListStatus = remote });

        Assert.Equal(["/", "/srv"], snapshot.Disks!.Select(disk => disk.Path));
        Assert.Equal(expected, snapshot.DiskListStatus);
    }

    [Theory]
    [InlineData(DiskListStatus.TimedOut)]
    [InlineData(DiskListStatus.Failed)]
    [InlineData(DiskListStatus.Skipped)]
    [InlineData(DiskListStatus.Paused)]
    [InlineData(DiskListStatus.NotRead)]
    public async Task No_list_keeps_the_reason(DiskListStatus remote)
    {
        var snapshot = await CollectAsync(BaseData with { DiskList = null, DiskListStatus = remote });

        Assert.Null(snapshot.Disks);
        Assert.Equal(remote, snapshot.DiskListStatus);
    }

    [Theory]
    [InlineData("")]
    [InlineData("df: no file systems processed\n")]
    public async Task A_list_with_no_usable_row_failed(string diskList)
    {
        var snapshot = await CollectAsync(BaseData with { DiskList = diskList, DiskListStatus = DiskListStatus.Complete });

        Assert.Null(snapshot.Disks);
        Assert.Equal(DiskListStatus.Failed, snapshot.DiskListStatus);
    }

    [Fact]
    public async Task An_unreadable_row_makes_the_list_partial()
    {
        var list = TwoDisks + "/dev/sdc1 ext4 not-a-number 1 1 1% /broken\n";

        var snapshot = await CollectAsync(BaseData with { DiskList = list, DiskListStatus = DiskListStatus.Complete });

        Assert.Equal(["/", "/srv"], snapshot.Disks!.Select(disk => disk.Path));
        Assert.Equal(DiskListStatus.Partial, snapshot.DiskListStatus);
    }

    [Fact]
    public async Task A_list_cut_above_32_is_partial()
    {
        var rows = string.Concat(Enumerable.Range(1, 40).Select(index =>
            $"/dev/sd{index} ext4 1000000 {index * 1000} 1000 {index}% /mnt/d{index:00}\n"));

        var snapshot = await CollectAsync(BaseData with { DiskList = Header + rows, DiskListStatus = DiskListStatus.Complete });

        Assert.Equal(32, snapshot.Disks!.Count);
        Assert.Equal(DiskListStatus.Partial, snapshot.DiskListStatus);
    }

    [Fact]
    public async Task A_container_s_host_files_are_left_out_and_the_list_stays_complete()
    {
        var snapshot = await CollectAsync(BaseData with { DiskList = DockerContainer, DiskListStatus = DiskListStatus.Complete });

        Assert.Equal(["/", "/data"], snapshot.Disks!.Select(disk => disk.Path));
        Assert.Equal(52, snapshot.Disks![0].UsagePercent);
        Assert.Equal(DiskListStatus.Complete, snapshot.DiskListStatus);
    }

    [Fact]
    public async Task A_real_disk_of_the_same_source_as_the_host_files_stays_and_the_list_stays_complete()
    {
        // Diffino #189: /var/lib/app/data is longer than /etc/hosts; it must not be dropped with the host files.
        var list = TwoDisks +
                   "/dev/nvme0n1p2 ext4 250000000000 120000000000 130000000000 48% /etc/hosts\n" +
                   "/dev/nvme0n1p2 ext4 250000000000 120000000000 130000000000 48% /var/lib/app/data\n" +
                   "/dev/nvme0n1p2 ext4 250000000000 120000000000 130000000000 48% /etc/hostname\n";

        var snapshot = await CollectAsync(BaseData with { DiskList = list, DiskListStatus = DiskListStatus.Complete });

        Assert.Equal(["/", "/srv", "/var/lib/app/data"], snapshot.Disks!.Select(disk => disk.Path));
        Assert.Equal(DiskListStatus.Complete, snapshot.DiskListStatus);
    }

    [Fact]
    public async Task A_list_of_only_a_container_s_host_files_is_no_list()
    {
        var list = Header + "/dev/nvme0n1p2 ext4 250000000000 120000000000 130000000000 48% /etc/hosts\n";

        var snapshot = await CollectAsync(BaseData with { DiskList = list, DiskListStatus = DiskListStatus.Complete });

        Assert.Null(snapshot.Disks);
        Assert.Equal(DiskListStatus.Failed, snapshot.DiskListStatus);
    }
}
