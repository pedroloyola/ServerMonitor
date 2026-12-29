using ServerMonitor.Collectors.MacOS;
using ServerMonitor.Collectors.Tests.MacOS.Fakes;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;
using ServerMonitor.Infrastructure.Collectors.MacOS;

namespace ServerMonitor.Collectors.Tests.MacOS;

/// <summary>SVA-71 PR 2: the macOS snapshot says whether its disk list is complete, as on Linux.</summary>
public sealed class MacOsMetricsCollectorDiskStatusTests
{
    private const string DfHeader = "Filesystem 1024-blocks Used Available Capacity Mounted on\n";

    private const string Df =
        DfHeader +
        "/dev/disk3s1s1 488245288 100000000 188245288 35% /\n" +
        "/dev/disk7s1 1000 990 10 99% /Volumes/Backup\n";

    private const string Mount =
        "/dev/disk3s1s1 on / (apfs, sealed, local, read-only, journaled)\n" +
        "/dev/disk7s1 on /Volumes/Backup (apfs, local, nodev, nosuid, journaled, noowners)\n";

    private static readonly MacOsMetricsRawData BaseData = new()
    {
        CpuTop = "CPU usage: 10.00% user, 5.00% sys, 85.00% idle\n",
        PhysicalMemory = "17179869184\n",
        RootFileSystem =
            "Filesystem   1024-blocks       Used  Available Capacity  Mounted on\n" +
            "/dev/disk3s1s1  488245288  100000000  188245288      35%  /\n",
        Hostname = "mac-studio\n"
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
        var result = await new MacOsMetricsCollector(remote).CollectAsync(new Server
        {
            Id = Guid.NewGuid(),
            Name = "mac-studio",
            Host = "10.0.0.42",
            Port = 22,
            Username = "deploy",
            OperatingSystem = ServerOperatingSystem.MacOS,
            AuthenticationMethod = AuthenticationMethod.Password
        });
        Assert.True(result.IsSuccess);
        return result.Snapshot!;
    }

    [Theory]
    [InlineData(DiskListStatus.Complete, DiskListStatus.Complete)]
    [InlineData(DiskListStatus.Partial, DiskListStatus.Partial)]
    public async Task A_list_keeps_df_s_own_status(DiskListStatus remote, DiskListStatus expected)
    {
        var snapshot = await CollectAsync(BaseData with { DiskList = Df, MountList = Mount, DiskListStatus = remote });

        Assert.Equal(["/", "/Volumes/Backup"], snapshot.Disks!.Select(disk => disk.Path));
        Assert.Equal(expected, snapshot.DiskListStatus);
    }

    [Fact]
    public async Task An_unreadable_disk_row_makes_the_list_partial()
    {
        var df = Df + "/dev/disk9s1 lots 1 1 1% /Volumes/Broken\n";

        var snapshot = await CollectAsync(BaseData with { DiskList = df, MountList = Mount, DiskListStatus = DiskListStatus.Complete });

        Assert.Equal(DiskListStatus.Partial, snapshot.DiskListStatus);
    }

    [Theory]
    [InlineData(DiskListStatus.TimedOut)]
    [InlineData(DiskListStatus.Failed)]
    [InlineData(DiskListStatus.Paused)]
    public async Task No_list_keeps_the_reason(DiskListStatus remote)
    {
        var snapshot = await CollectAsync(BaseData with { DiskListStatus = remote });

        Assert.Null(snapshot.Disks);
        Assert.Equal(remote, snapshot.DiskListStatus);
    }
}
