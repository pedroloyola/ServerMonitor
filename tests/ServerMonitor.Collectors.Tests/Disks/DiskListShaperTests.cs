using ServerMonitor.Collectors.Disks;
using ServerMonitor.Core.Models;

namespace ServerMonitor.Collectors.Tests.Disks;

public sealed class DiskListShaperTests
{
    private static ServerDiskUsage Disk(string path, double percent) =>
        new(path, 1000, (long)(percent * 10), percent, IsSystemDisk: path == "/");

    [Fact]
    public void Shape_PutsTheSystemDiskFirstThenByPath()
    {
        var disks = DiskListShaper.Shape([Disk("/srv", 10), Disk("/", 40), Disk("/data", 90)], null, null, null)!;

        Assert.Equal(["/", "/data", "/srv"], disks.Select(disk => disk.Path));
        Assert.True(disks[0].IsSystemDisk);
    }

    [Fact]
    public void Shape_ListWithoutRoot_AddsTheSystemDiskFromTodaysReading()
    {
        var disks = DiskListShaper.Shape([Disk("/srv", 10)], 5000, 2600, 52)!;

        Assert.Equal(new ServerDiskUsage("/", 5000, 2600, 52, IsSystemDisk: true), disks[0]);
        Assert.Equal("/srv", disks[1].Path);
    }

    [Fact]
    public void Shape_RootInTheList_PreservesPoolAggregate()
    {
        var disks = DiskListShaper.Shape([Disk("/", 49)], 5000, 2600, 52)!;

        Assert.Equal(Disk("/", 49), Assert.Single(disks));
    }

    [Fact]
    public void Shape_FortyDisksWithTheFullestLast_KeepsRootAndTheFullest()
    {
        var rows = Enumerable.Range(1, 38).Select(index => Disk($"/mnt/d{index:00}", index)).ToList();
        rows.Insert(0, Disk("/", 5));
        rows.Add(Disk("/mnt/zz-full", 99));

        var disks = DiskListShaper.Shape(rows, null, null, null)!;

        Assert.Equal(DiskListShaper.MaximumDisks, disks.Count);
        Assert.Equal("/", disks[0].Path);
        Assert.Contains(disks, disk => disk.Path == "/mnt/zz-full");

        // The 31 others are the fullest: d09..d38 and zz-full; the emptiest (d00..d08) are left out.
        Assert.DoesNotContain(disks, disk => disk.Path == "/mnt/d08");
        Assert.Contains(disks, disk => disk.Path == "/mnt/d09");
    }

    [Fact]
    public void Shape_HiddenAndBidiCharacters_AreRemoved()
    {
        var path = "/mnt/" + "\u202Egpj" + "\u200B" + "\u0007" + "\n" + "data" + "\u2028";

        var disk = Assert.Single(DiskListShaper.Shape([Disk(path, 50)], null, null, null)!);

        Assert.Equal("/mnt/gpjdata", disk.Path);
    }

    [Fact]
    public void Shape_OverlongPath_IsShortenedAndTheRowKept()
    {
        var path = "/mnt/" + new string('a', 400) + "/the-end";

        var disk = Assert.Single(DiskListShaper.Shape([Disk(path, 97)], null, null, null)!);

        Assert.Equal(DiskListShaper.MaximumPathLength, disk.Path.Length);
        Assert.StartsWith("…", disk.Path, StringComparison.Ordinal);
        Assert.EndsWith("/the-end", disk.Path, StringComparison.Ordinal);
        Assert.Equal(97, disk.UsagePercent);
    }

    [Fact]
    public void Shape_OverlongPath_NeverStartsInsideASurrogatePair()
    {
        var path = "/" + string.Concat(Enumerable.Repeat("\U0001F4BE", 200));

        var disk = Assert.Single(DiskListShaper.Shape([Disk(path, 50)], null, null, null)!);

        Assert.False(char.IsLowSurrogate(disk.Path[1]));
        Assert.True(disk.Path.Length <= DiskListShaper.MaximumPathLength);
    }

    [Fact]
    public void Shape_SameShortenedSuffix_KeepsBothDisks()
    {
        var suffix = new string('x', 300);
        var disks = DiskListShaper.Shape([Disk("/a/" + suffix, 99), Disk("/b/" + suffix, 10)], null, null, null)!;

        Assert.Equal(2, disks.Count);
        Assert.Contains(disks, disk => disk.UsagePercent == 99);
    }

    [Fact]
    public void Shape_NoRows_IsNull()
    {
        Assert.Null(DiskListShaper.Shape(null, 5000, 2600, 52));
        Assert.Null(DiskListShaper.Shape([], 5000, 2600, 52));
        Assert.Null(DiskListShaper.Shape([Disk("\u200B", 50)], null, null, null));
    }
}
