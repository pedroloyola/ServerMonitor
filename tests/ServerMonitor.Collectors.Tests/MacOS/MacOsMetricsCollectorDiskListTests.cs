using ServerMonitor.Collectors.MacOS;
using ServerMonitor.Collectors.Tests.MacOS.Fakes;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;
using ServerMonitor.Infrastructure.Collectors.MacOS;

namespace ServerMonitor.Collectors.Tests.MacOS;

/// <summary>SVA-71 PR 1: the disk list is extra; the three existing disk fields stay today's root reading.</summary>
public sealed class MacOsMetricsCollectorDiskListTests
{
    private const string DfHeader = "Filesystem 1024-blocks Used Available Capacity Mounted on\n";

    private const string RootMount = "/dev/disk3s1s1 on / (apfs, sealed, local, read-only, journaled)\n";

    private static readonly MacOsMetricsRawData BaseData = new()
    {
        CpuTop = "CPU usage: 10.00% user, 5.00% sys, 85.00% idle\n",
        PhysicalMemory = "17179869184\n",
        RootFileSystem =
            "Filesystem   1024-blocks       Used  Available Capacity  Mounted on\n" +
            "/dev/disk3s1s1  488245288  100000000  188245288      35%  /\n",
        Hostname = "mac-studio\n"
    };

    public static TheoryData<string?, string?> DiskLists => new()
    {
        { null, null },
        { DfHeader + "/dev/disk3s1s1 488245288 100000000 188245288 35% /\n", null },
        { DfHeader + "/dev/disk3s1s1 488245288 100000000 188245288 35% /\n", RootMount },
        {
            DfHeader + "/dev/disk3s1s1 488245288 100000000 188245288 35% /\n" +
            "/dev/disk7s1 1000 990 10 99% /Volumes/Backup\n",
            RootMount + "/dev/disk7s1 on /Volumes/Backup (apfs, local, nodev, nosuid, journaled, noowners)\n"
        }
    };

    private static Server MacServer() => new()
    {
        Id = Guid.NewGuid(),
        Name = "mac-studio",
        Host = "10.0.0.42",
        Port = 22,
        Username = "deploy",
        OperatingSystem = ServerOperatingSystem.MacOS,
        AuthenticationMethod = AuthenticationMethod.Password
    };

    private static async Task<ServerMetricsSnapshot> CollectAsync(MacOsMetricsRawData data)
    {
        var remote = new FakeMacOsMetricsRemoteSource
        {
            Result = new MacOsMetricsRemoteResult
            {
                ConnectionResult = new SshConnectionResult
                {
                    State = ServerConnectionState.Connected,
                    DetectedOperatingSystem = ServerOperatingSystem.MacOS
                },
                Data = data
            }
        };
        var result = await new MacOsMetricsCollector(remote).CollectAsync(MacServer());
        Assert.True(result.IsSuccess);
        return result.Snapshot!;
    }

    [Theory]
    [MemberData(nameof(DiskLists))]
    public async Task CollectAsync_AnyDiskList_LeavesTheThreeDiskFieldsAsToday(string? df, string? mount)
    {
        var today = await CollectAsync(BaseData);
        var withList = await CollectAsync(BaseData with { DiskList = df, MountList = mount });

        Assert.Null(today.Disks);
        Assert.Equal(today.DiskUsedBytes, withList.DiskUsedBytes);
        Assert.Equal(today.DiskTotalBytes, withList.DiskTotalBytes);
        Assert.Equal(today.DiskUsagePercent, withList.DiskUsagePercent);
    }

    [Fact]
    public async Task CollectAsync_ListWithAnExternalDisk_HasTheSystemDiskFirst()
    {
        var snapshot = await CollectAsync(BaseData with
        {
            DiskList = DfHeader + "/dev/disk7s1 1000 990 10 99% /Volumes/Backup\n",
            MountList = RootMount + "/dev/disk7s1 on /Volumes/Backup (apfs, local, nodev, nosuid, journaled, noowners)\n"
        });

        Assert.NotNull(snapshot.Disks);
        Assert.Equal(["/", "/Volumes/Backup"], snapshot.Disks.Select(disk => disk.Path));
        Assert.Equal(snapshot.DiskUsagePercent, snapshot.Disks[0].UsagePercent);
        Assert.Equal(99, snapshot.Disks[1].UsagePercent);
    }
}
