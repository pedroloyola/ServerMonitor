using System.Globalization;
using System.Text.RegularExpressions;
using ServerMonitor.Core.Models;

namespace ServerMonitor.Collectors.Linux.Parsing;

/// <summary>
/// Parses the Linux disk list (SVA-71): <c>LC_ALL=C df -P -B1 -l -T -t ...</c>, one row per mount of Filesystem, Type,
/// 1-blocks, Used, Available, Capacity and Mounted-on, the path being the rest of the line (spaces kept). Rows that do
/// not parse are skipped, so the rows df still printed when it exits 1 count. Kept: the local types the command asks
/// for, again checked here. Dropped: <c>/dev/loop*</c> sources (snaps and images), <c>/boot</c>, <c>/boot/efi</c> and
/// <c>/efi</c>. Rows of one source (bind mounts, btrfs subvolumes) count once, under <c>/</c> if one is there, else the
/// shortest path. ZFS datasets are grouped by pool, from df alone: used is the sum of the datasets' used and the total is
/// that plus the pool's free space counted once. Snapshots and zvols are not in any dataset's used, so a pool can read a
/// little low. Returns null when no row is valid.
/// </summary>
public static partial class DiskListParser
{
    private static readonly HashSet<string> LocalTypes = new(StringComparer.Ordinal)
    {
        "ext2", "ext3", "ext4", "xfs", "btrfs", "zfs", "f2fs", "bcachefs", "jfs", "vfat", "exfat", "ntfs3", "fuseblk"
    };

    private static readonly HashSet<string> BootPaths = new(StringComparer.Ordinal) { "/boot", "/boot/efi", "/efi" };

    public static IReadOnlyList<ServerDiskUsage>? Parse(string? dfOutput)
    {
        if (string.IsNullOrWhiteSpace(dfOutput))
        {
            return null;
        }

        var rows = new List<Row>();
        foreach (var rawLine in dfOutput.Split('\n'))
        {
            var match = RowPattern().Match(rawLine.TrimEnd('\r'));
            if (!match.Success)
            {
                continue;
            }

            var source = match.Groups["source"].Value;
            var type = match.Groups["type"].Value;
            var path = match.Groups["path"].Value;
            if (!LocalTypes.Contains(type)
                || source.StartsWith("/dev/loop", StringComparison.Ordinal)
                || BootPaths.Contains(path)
                || !TryNumber(match.Groups["total"].Value, out var total)
                || !TryNumber(match.Groups["used"].Value, out var used)
                || !TryNumber(match.Groups["available"].Value, out var available)
                || !int.TryParse(match.Groups["capacity"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var capacity)
                || total <= 0
                || used > total
                || capacity > 100)
            {
                continue;
            }

            rows.Add(new Row(source, type, path, total, used, available, capacity));
        }

        var disks = new List<ServerDiskUsage>();
        foreach (var group in rows.GroupBy(static row => GroupKey(row), StringComparer.Ordinal))
        {
            var members = group.ToList();
            var path = PathOf(members);
            if (members[0].Type == "zfs")
            {
                if (Pool(members) is { } pool)
                {
                    disks.Add(pool with { Path = path, IsSystemDisk = path == "/" });
                }

                continue;
            }

            var representative = members.First(member => member.Path == path);
            disks.Add(new ServerDiskUsage(
                path,
                representative.Total,
                representative.Used,
                representative.Capacity,
                IsSystemDisk: path == "/"));
        }

        return disks.Count == 0 ? null : disks;
    }

    private static string GroupKey(Row row) =>
        row.Type == "zfs"
            ? "zfs:" + row.Source.Split('/', 2)[0]
            : "dev:" + row.Source;

    private static string PathOf(IReadOnlyList<Row> members) =>
        members.Any(static member => member.Path == "/")
            ? "/"
            : members
                .Select(static member => member.Path)
                .OrderBy(static path => path.Length)
                .ThenBy(static path => path, StringComparer.Ordinal)
                .First();

    private static ServerDiskUsage? Pool(IReadOnlyList<Row> datasets)
    {
        try
        {
            checked
            {
                long used = 0;
                foreach (var dataset in datasets.DistinctBy(static row => row.Source, StringComparer.Ordinal))
                {
                    used += dataset.Used;
                }

                // Every dataset of a pool shows the same pool free space, less where a quota caps it.
                var free = datasets.Max(static dataset => dataset.Available);
                var total = used + free;
                if (total <= 0)
                {
                    return null;
                }

                var percent = Math.Ceiling(used * 100d / total);
                return new ServerDiskUsage(string.Empty, total, used, percent, IsSystemDisk: false);
            }
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static bool TryNumber(string text, out long value) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    [GeneratedRegex(
        @"^(?<source>\S+)\s+(?<type>\S+)\s+(?<total>\d+)\s+(?<used>\d+)\s+(?<available>\d+)\s+(?<capacity>\d+)%\s+(?<path>/.*)$",
        RegexOptions.CultureInvariant)]
    private static partial Regex RowPattern();

    private sealed record Row(string Source, string Type, string Path, long Total, long Used, long Available, int Capacity);
}
