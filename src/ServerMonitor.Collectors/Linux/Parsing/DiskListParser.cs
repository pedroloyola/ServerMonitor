using System.Globalization;
using System.Text.RegularExpressions;
using ServerMonitor.Core.Models;

namespace ServerMonitor.Collectors.Linux.Parsing;

/// <summary>
/// Parses the Linux disk list (SVA-71): <c>LC_ALL=C df -P -B1 -l -T -t ...</c>, one row per mount of Filesystem, Type,
/// 1-blocks, Used, Available, Capacity and Mounted-on, the path being the rest of the line (spaces kept). Rows that do
/// not parse are skipped, so the rows df still printed when it exits 1 count. Kept: the local types the command asks
/// for, again checked here. Dropped: <c>/dev/loop*</c> sources (snaps and images), <c>/boot</c>, <c>/boot/efi</c> and
/// <c>/efi</c>, and the host files a container runtime bind-mounts into a container with an overlay root
/// (<c>/etc/hosts</c>, <c>/etc/hostname</c>, <c>/etc/resolv.conf</c>), before grouping, so one of them never stands for
/// a real disk of the same source. Rows of one source (bind mounts, btrfs subvolumes) count once, under <c>/</c> if one
/// is there, else the shortest path. ZFS datasets are grouped by pool, from df alone: used is the sum of the datasets' used and the total is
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

    /// <summary>
    /// Files a container runtime bind-mounts from the host into a container with an overlay root (SVA-71 PR 2). df
    /// shows the host's disk at each of them, which is not a disk of this server. They are left out before rows are
    /// grouped by source: as the shortest path of a group they would otherwise stand for a real disk and hide it.
    /// </summary>
    private static readonly HashSet<string> ContainerHostFiles = new(StringComparer.Ordinal)
    {
        "/etc/hosts", "/etc/hostname", "/etc/resolv.conf"
    };

    public static IReadOnlyList<ServerDiskUsage>? Parse(string? dfOutput) => ParseList(dfOutput).Disks;

    /// <summary>
    /// As <see cref="Parse"/>, and whether a row was dropped because it could not be read (SVA-71 PR 2): a line after
    /// the header that is not a df row, a kept row with bad numbers, or a ZFS pool too large to add up. The rows left
    /// out on purpose (other types, loop devices, boot paths, container host files) are not counted.
    /// </summary>
    public static ParsedDiskList ParseList(string? dfOutput)
    {
        if (string.IsNullOrWhiteSpace(dfOutput))
        {
            return new ParsedDiskList(null, DroppedUnreadableRows: false);
        }

        var dropped = false;
        var header = true;
        var rows = new List<Row>();
        foreach (var rawLine in dfOutput.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var match = RowPattern().Match(line);
            if (!match.Success)
            {
                // The first line is df's own header; any later line that is not a row is a disk we could not read.
                dropped |= !header;
                header = false;
                continue;
            }

            header = false;
            var source = match.Groups["source"].Value;
            var type = match.Groups["type"].Value;
            var path = match.Groups["path"].Value;
            if (!LocalTypes.Contains(type)
                || source.StartsWith("/dev/loop", StringComparison.Ordinal)
                || BootPaths.Contains(path)
                || ContainerHostFiles.Contains(path))
            {
                continue;
            }

            if (!TryNumber(match.Groups["total"].Value, out var total)
                || !TryNumber(match.Groups["used"].Value, out var used)
                || !TryNumber(match.Groups["available"].Value, out var available)
                || !int.TryParse(match.Groups["capacity"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var capacity)
                || total <= 0
                || used > total
                || capacity > 100)
            {
                dropped = true;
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
                else
                {
                    dropped = true;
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

        return new ParsedDiskList(disks.Count == 0 ? null : disks, dropped);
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

/// <summary>The disks a list parser read, and whether it dropped a row it could not read (SVA-71 PR 2).</summary>
public sealed record ParsedDiskList(IReadOnlyList<ServerDiskUsage>? Disks, bool DroppedUnreadableRows);
