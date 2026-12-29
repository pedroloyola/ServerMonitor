using ServerMonitor.Collectors.Linux;
using ServerMonitor.Collectors.Tests.Linux.Fakes;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;
using ServerMonitor.Infrastructure.Collectors.Linux;

namespace ServerMonitor.Collectors.Tests.Linux;

/// <summary>SVA-71 PR 1: the disk list is extra; the three existing disk fields stay today's root reading.</summary>
public sealed class LinuxMetricsCollectorDiskListTests
{
    private const string Header = "Filesystem     Type     1-blocks         Used    Available Capacity Mounted on\n";

    private static readonly LinuxMetricsRawData BaseData = new()
    {
        FirstCpuStat = "cpu  100 0 0 800 0 0 0 0 0 0\n",
        SecondCpuStat = "cpu  150 0 0 850 0 0 0 0 0 0\n",
        MemInfo = "MemTotal: 16000000 kB\nMemAvailable: 10000000 kB\n",
        RootFileSystem = "Filesystem     1-blocks      Used   Available Capacity Mounted on\n" +
                         "/dev/sda1    21474836480 10737418240 10200547328      52% /\n",
        Hostname = "web-01\n"
    };

    public static TheoryData<string?> DiskLists => new()
    {
        null,
        "",
        "df: unrecognized option '-l'\nBusyBox v1.36.1\n",
        "df: no file systems processed\n",
        Header + "/dev/sda1 ext4 21474836480 10000000000 11474836480 47% /\n",
        Header + "/dev/sdb1 xfs 4000000000000 3800000000000 200000000000 95% /srv\n",
        Header + "/dev/sda1 ext4 21474836480 10000000000 11474836480 47% /\n" +
                 "/dev/sdb1 xfs 4000000000000 3800000000000 200000000000 95% /srv\n"
    };

    private static Server LinuxServer() => new()
    {
        Id = Guid.NewGuid(),
        Name = "web-01",
        Host = "10.0.0.5",
        Port = 22,
        Username = "deploy",
        OperatingSystem = ServerOperatingSystem.Linux,
        AuthenticationMethod = AuthenticationMethod.Password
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
        var result = await new LinuxMetricsCollector(remote).CollectAsync(LinuxServer());
        Assert.True(result.IsSuccess);
        return result.Snapshot!;
    }

    [Theory]
    [MemberData(nameof(DiskLists))]
    public async Task CollectAsync_AnyDiskList_LeavesTheThreeDiskFieldsAsToday(string? diskList)
    {
        var today = await CollectAsync(BaseData);
        var withList = await CollectAsync(BaseData with { DiskList = diskList });

        Assert.Null(today.Disks);
        Assert.Equal(10737418240, today.DiskUsedBytes);
        Assert.Equal(21474836480, today.DiskTotalBytes);
        Assert.Equal(52, today.DiskUsagePercent);
        Assert.Equal(today.DiskUsedBytes, withList.DiskUsedBytes);
        Assert.Equal(today.DiskTotalBytes, withList.DiskTotalBytes);
        Assert.Equal(today.DiskUsagePercent, withList.DiskUsagePercent);
    }

    [Fact]
    public async Task CollectAsync_RootTypeNotOnTheList_AddsTheSystemDiskFromTodaysReading()
    {
        // e.g. / on a type the list does not ask for: df lists only /srv.
        var snapshot = await CollectAsync(BaseData with
        {
            DiskList = Header + "/dev/sdb1 xfs 4000000000000 3800000000000 200000000000 95% /srv\n"
        });

        Assert.NotNull(snapshot.Disks);
        Assert.Equal(2, snapshot.Disks.Count);
        Assert.Equal(new ServerDiskUsage("/", 21474836480, 10737418240, 52, IsSystemDisk: true), snapshot.Disks[0]);
        Assert.Equal("/srv", snapshot.Disks[1].Path);
    }

    [Fact]
    public async Task CollectAsync_RootPool_KeepsAggregateSeparateFromLegacyReading()
    {
        var snapshot = await CollectAsync(BaseData with
        {
            DiskList = Header + "pool/root zfs 100 30 70 30% /\npool/data zfs 170 100 70 59% /data\npool/data zfs 170 100 70 59% /bind\n"
        });

        var disk = Assert.Single(snapshot.Disks!);
        Assert.Equal(new ServerDiskUsage("/", 200, 130, 65, IsSystemDisk: true), disk);
        Assert.Equal(52, snapshot.DiskUsagePercent);
    }

    [Fact]
    public async Task CollectAsync_ListWithoutAValidRow_IsNullNeverEmpty()
    {
        var snapshot = await CollectAsync(BaseData with { DiskList = "df: no file systems processed\n" });

        Assert.Null(snapshot.Disks);
    }

    [Fact]
    public async Task CollectAsync_ListButNoRootReading_KeepsTheListAndUnknownFieldsStayNull()
    {
        var snapshot = await CollectAsync(BaseData with
        {
            RootFileSystem = null,
            DiskList = Header + "/dev/sdb1 xfs 4000000000000 3800000000000 200000000000 95% /srv\n"
        });

        Assert.Null(snapshot.DiskUsagePercent);
        Assert.Null(snapshot.DiskTotalBytes);
        Assert.Equal("/srv", Assert.Single(snapshot.Disks!).Path);
    }
}
