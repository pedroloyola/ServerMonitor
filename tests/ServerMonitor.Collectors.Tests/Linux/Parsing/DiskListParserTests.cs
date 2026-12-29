using ServerMonitor.Collectors.Linux.Parsing;

namespace ServerMonitor.Collectors.Tests.Linux.Parsing;

public sealed class DiskListParserTests
{
    private const string Header = "Filesystem     Type     1-blocks         Used    Available Capacity Mounted on\n";

    [Fact]
    public void Parse_LocalDisks_ReadsEachWithDfCapacity()
    {
        var output = Header +
                     "/dev/sda2      ext4  100000000000  52000000000  43000000000      55% /\n" +
                     "/dev/sdb1      xfs  4000000000000 3800000000000 200000000000      95% /srv/media library\n";

        var disks = DiskListParser.Parse(output)!;

        Assert.Equal(2, disks.Count);
        var root = Assert.Single(disks, disk => disk.Path == "/");
        Assert.True(root.IsSystemDisk);
        Assert.Equal(55, root.UsagePercent);
        var media = Assert.Single(disks, disk => disk.Path == "/srv/media library");
        Assert.False(media.IsSystemDisk);
        Assert.Equal(4000000000000, media.TotalBytes);
        Assert.Equal(3800000000000, media.UsedBytes);
        Assert.Equal(95, media.UsagePercent);
    }

    [Fact]
    public void Parse_LoopBootAndOtherTypes_AreDropped()
    {
        var output = Header +
                     "/dev/sda2      ext4  100000000000  52000000000  43000000000      55% /\n" +
                     "/dev/loop3     ext4     104857600    104857600            0     100% /snap/core/1\n" +
                     "/dev/sda1      ext4    1000000000    900000000    100000000      90% /boot\n" +
                     "/dev/nvme0n1p1 vfat     536870912     10000000    526870912       2% /boot/efi\n" +
                     "/dev/nvme0n1p9 vfat     536870912     10000000    526870912       2% /efi\n" +
                     "tmpfs          tmpfs   8000000000            0   8000000000       0% /dev/shm\n" +
                     "server:/share  nfs4  9000000000000 8900000000000 100000000000     99% /mnt/nas\n";

        var disk = Assert.Single(DiskListParser.Parse(output)!);

        Assert.Equal("/", disk.Path);
    }

    [Fact]
    public void Parse_RowsOfOneSource_CountOnceUnderRootOrShortestPath()
    {
        var output = Header +
                     "/dev/sda2      btrfs 100000000000  52000000000  43000000000      55% /home\n" +
                     "/dev/sda2      btrfs 100000000000  52000000000  43000000000      55% /\n" +
                     "/dev/sdb1      ext4  200000000000  20000000000 170000000000      11% /srv/data/backups\n" +
                     "/dev/sdb1      ext4  200000000000  20000000000 170000000000      11% /srv/data\n";

        var disks = DiskListParser.Parse(output)!;

        Assert.Equal(["/", "/srv/data"], disks.Select(disk => disk.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Parse_ContainerHostFiles_NeverStandForADiskOfTheirSource_Alone()
    {
        // Diffino #189: the real mount's path is longer than /etc/hosts, so grouping first would keep /etc/hosts.
        var output = Header +
                     "/dev/nvme0n1p2 ext4 250000000000 120000000000 130000000000      48% /etc/hosts\n" +
                     "/dev/nvme0n1p2 ext4 250000000000 120000000000 130000000000      48% /etc/hostname\n" +
                     "/dev/nvme0n1p2 ext4 250000000000 120000000000 130000000000      48% /etc/resolv.conf\n" +
                     "/dev/nvme0n1p2 ext4 250000000000 120000000000 130000000000      48% /var/lib/app/data\n";

        var parsed = DiskListParser.ParseList(output);

        var disk = Assert.Single(parsed.Disks!);
        Assert.Equal("/var/lib/app/data", disk.Path);
        Assert.Equal(48, disk.UsagePercent);
        Assert.False(parsed.DroppedUnreadableRows);
    }

    [Fact]
    public void Parse_ContainerHostFiles_NeverStandForADiskOfTheirSource_NextToAnotherDisk()
    {
        var output = Header +
                     "/dev/sdb1      xfs  4000000000000 3800000000000 200000000000      95% /srv\n" +
                     "/dev/nvme0n1p2 ext4 250000000000 120000000000 130000000000      48% /etc/hosts\n" +
                     "/dev/nvme0n1p2 ext4 250000000000 120000000000 130000000000      48% /var/lib/app/data\n" +
                     "/dev/nvme0n1p2 ext4 250000000000 120000000000 130000000000      48% /etc/resolv.conf\n";

        var parsed = DiskListParser.ParseList(output);

        Assert.Equal(["/srv", "/var/lib/app/data"], parsed.Disks!.Select(disk => disk.Path).Order(StringComparer.Ordinal));
        Assert.False(parsed.DroppedUnreadableRows);
    }

    [Fact]
    public void Parse_OnlyContainerHostFiles_IsNoList()
    {
        var output = Header +
                     "/dev/nvme0n1p2 ext4 250000000000 120000000000 130000000000      48% /etc/hosts\n" +
                     "/dev/nvme0n1p2 ext4 250000000000 120000000000 130000000000      48% /etc/hostname\n";

        var parsed = DiskListParser.ParseList(output);

        Assert.Null(parsed.Disks);
        Assert.False(parsed.DroppedUnreadableRows);
    }

    [Fact]
    public void Parse_ZfsDatasets_AreOnePoolWithFreeSpaceCountedOnce()
    {
        var output = Header +
                     "rpool/ROOT/pve-1 zfs  60000000000  20000000000  40000000000      34% /\n" +
                     "tank             zfs  40000000000      1000000  40000000000       1% /tank\n" +
                     "tank/media       zfs 100000000000  60000000000  40000000000      60% /tank/media\n" +
                     "tank/backups     zfs  60000000000  20000000000  40000000000      34% /tank/backups\n";

        var disks = DiskListParser.Parse(output)!;

        Assert.Equal(2, disks.Count);
        var tank = Assert.Single(disks, disk => disk.Path == "/tank");
        Assert.Equal(80001000000, tank.UsedBytes);
        Assert.Equal(120001000000, tank.TotalBytes);
        Assert.Equal(67, tank.UsagePercent); // 66.67 rounded up
        Assert.True(Assert.Single(disks, disk => disk.Path == "/").IsSystemDisk);
    }

    [Fact]
    public void Parse_PartialOutputOfAFailedDf_KeepsTheValidRows()
    {
        // What df prints with exit status 1 when one mount cannot be read: an error on stderr, the rest on stdout.
        var output = Header +
                     "/dev/sda2      ext4  100000000000  52000000000  43000000000      55% /\n" +
                     "/dev/sdc1      ext4             -            -            -        - /mnt/broken\n" +
                     "/dev/sdb1      ext4  200000000000  20000000000 170000000000      11% /srv\n";

        var disks = DiskListParser.Parse(output)!;

        Assert.Equal(["/", "/srv"], disks.Select(disk => disk.Path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(Header)]
    [InlineData("df: no file systems processed\n")]
    [InlineData("/dev/sda2 ext4 100 200 0 55% /\n")]
    [InlineData("/dev/sda2 ext4 100 50 50 101% /\n")]
    [InlineData("/dev/sda2 ext4 0 0 0 0% /\n")]
    public void Parse_NothingValid_IsNull(string? output) =>
        Assert.Null(DiskListParser.Parse(output));
}
