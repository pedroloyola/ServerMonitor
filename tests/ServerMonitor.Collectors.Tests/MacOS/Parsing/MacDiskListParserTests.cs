using ServerMonitor.Collectors.MacOS.Parsing;

namespace ServerMonitor.Collectors.Tests.MacOS.Parsing;

public sealed class MacDiskListParserTests
{
    // Shaped as a real macOS 27 df -P -k -l (a Mac mini with Xcode simulators), plus an external drive.
    private const string Df =
        "Filesystem     1024-blocks      Used Available Capacity  Mounted on\n" +
        "/dev/disk3s1s1   482797652  13431568 119873588    11%    /\n" +
        "/dev/disk3s6     482797652   1048596 119873588     1%    /System/Volumes/VM\n" +
        "/dev/disk3s2     482797652   7239544 119873588     6%    /System/Volumes/Preboot\n" +
        "/dev/disk3s4     482797652      3524 119873588     1%    /System/Volumes/Update\n" +
        "/dev/disk1s2        512000     19136    469784     4%    /System/Volumes/xarts\n" +
        "/dev/disk1s1        512000      7208    469784     2%    /System/Volumes/iSCPreboot\n" +
        "/dev/disk1s3        512000      4608    469784     1%    /System/Volumes/Hardware\n" +
        "/dev/disk3s5     482797652 338869484 119873588    74%    /System/Volumes/Data\n" +
        "/dev/disk3s3     482797652   2063256 119873588     2%    /Volumes/Recovery\n" +
        "/dev/disk5s1      19531776  18964532    517676    98%    /Library/Developer/CoreSimulator/Volumes/iOS_23A343\n" +
        "devices -- file:///Users/server/Library/Containers/com.apple.CoreDevice    0    0    0   0%    /Users/server/Library/Containers/x\n" +
        "/dev/disk7s1    1953513472 1562810778 390702694    80%    /Volumes/Backup Drive\n" +
        "/dev/disk7s2     976756736  97675673 879081063    10%    /Volumes/Fotos (velhas)\n";

    private const string Mount =
        "/dev/disk3s1s1 on / (apfs, sealed, local, read-only, journaled)\n" +
        "devfs on /dev (devfs, local, nobrowse)\n" +
        "/dev/disk3s6 on /System/Volumes/VM (apfs, local, noexec, journaled, noatime, nobrowse)\n" +
        "/dev/disk3s2 on /System/Volumes/Preboot (apfs, local, journaled, nobrowse)\n" +
        "/dev/disk3s4 on /System/Volumes/Update (apfs, local, journaled, nobrowse)\n" +
        "/dev/disk1s2 on /System/Volumes/xarts (apfs, local, noexec, journaled, noatime, nobrowse)\n" +
        "/dev/disk1s1 on /System/Volumes/iSCPreboot (apfs, local, journaled, nobrowse)\n" +
        "/dev/disk1s3 on /System/Volumes/Hardware (apfs, local, journaled, nobrowse)\n" +
        "/dev/disk3s5 on /System/Volumes/Data (apfs, local, journaled, nobrowse, protect, root data)\n" +
        "map auto_home on /System/Volumes/Data/home (autofs, automounted, nobrowse)\n" +
        "/dev/disk3s3 on /Volumes/Recovery (apfs, local, journaled, nobrowse)\n" +
        "/dev/disk5s1 on /Library/Developer/CoreSimulator/Volumes/iOS_23A343 (apfs, local, nodev, nosuid, read-only, journaled, noowners, nobrowse)\n" +
        "/dev/disk7s1 on /Volumes/Backup Drive (apfs, local, nodev, nosuid, journaled, noowners)\n" +
        "/dev/disk7s2 on /Volumes/Fotos (velhas) (apfs, local, nodev, nosuid, journaled, noowners)\n";

    [Fact]
    public void Parse_RealShapedMac_CountsEachContainerOnceAndLeavesOutReadOnlyImages()
    {
        var disks = MacDiskListParser.Parse(Df, Mount)!;

        Assert.Equal(2, disks.Count);

        var system = Assert.Single(disks, disk => disk.IsSystemDisk);
        Assert.Equal("/", system.Path);
        Assert.Equal(482797652L * 1024, system.TotalBytes);
        Assert.Equal((482797652L - 119873588) * 1024, system.UsedBytes);
        Assert.Equal(75.17, Math.Round(system.UsagePercent, 2));

        // Two volumes of one external container count once, under the shortest path.
        var backup = Assert.Single(disks, disk => !disk.IsSystemDisk);
        Assert.Equal("/Volumes/Backup Drive", backup.Path);
        Assert.Equal(80, Math.Round(backup.UsagePercent));

        // The simulator image at 98% is read-only: never on the list, so it can never alert.
        Assert.DoesNotContain(disks, disk => disk.Path.Contains("CoreSimulator", StringComparison.Ordinal));
    }

    [Fact]
    public void Parse_NonApfsPartitions_AreEachTheirOwnDisk()
    {
        const string df =
            "Filesystem 1024-blocks Used Available Capacity Mounted on\n" +
            "/dev/disk3s1s1 1000 500 500 50% /\n" +
            "/dev/disk4s1 2000 1800 200 90% /Volumes/Old HFS\n" +
            "/dev/disk4s2 4000 400 3600 10% /Volumes/Card\n";
        const string mount =
            "/dev/disk3s1s1 on / (apfs, sealed, local, read-only, journaled)\n" +
            "/dev/disk4s1 on /Volumes/Old HFS (hfs, local, nodev, nosuid, journaled)\n" +
            "/dev/disk4s2 on /Volumes/Card (exfat, local, nodev, nosuid, noowners)\n";

        var disks = MacDiskListParser.Parse(df, mount)!;

        Assert.Equal(["/", "/Volumes/Card", "/Volumes/Old HFS"], disks.Select(disk => disk.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Parse_RowWithoutMountLine_IsSkipped()
    {
        const string df =
            "Filesystem 1024-blocks Used Available Capacity Mounted on\n" +
            "/dev/disk3s1s1 1000 500 500 50% /\n" +
            "/dev/disk8s1 2000 1990 10 100% /Volumes/Unknown\n";
        const string mount = "/dev/disk3s1s1 on / (apfs, sealed, local, read-only, journaled)\n";

        var disk = Assert.Single(MacDiskListParser.Parse(df, mount)!);

        Assert.Equal("/", disk.Path);
    }

    [Theory]
    [InlineData(null, Mount)]
    [InlineData(Df, null)]
    [InlineData("", Mount)]
    [InlineData("Filesystem 1024-blocks Used Available Capacity Mounted on\n", Mount)]
    public void Parse_NothingValid_IsNull(string? df, string? mount) =>
        Assert.Null(MacDiskListParser.Parse(df, mount));
}
