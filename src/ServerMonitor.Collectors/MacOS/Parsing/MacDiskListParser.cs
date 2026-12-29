using System.Globalization;
using System.Text.RegularExpressions;
using ServerMonitor.Collectors.Linux.Parsing;
using ServerMonitor.Core.Models;

namespace ServerMonitor.Collectors.MacOS.Parsing;

/// <summary>
/// Parses the macOS disk list (SVA-71) from <c>df -P -k -l</c> and <c>mount</c>. Only <c>/dev/diskN...</c> rows count;
/// rows that do not parse are skipped, so the rows df still printed when it exits 1 count. A row with no matching
/// <c>mount</c> line is skipped too: without it, read-only is unknown. APFS volumes share their container's space, so
/// they are grouped by container (<c>diskN</c>) and count once (the SVA-72 rule); any other type is its own disk. A
/// container counts when it holds <c>/</c> or a writable volume outside <c>/System/Volumes/</c> and
/// <c>/Volumes/Recovery</c>; so read-only images (simulator runtimes, installers) and the system's own helper
/// containers are left out, however full. A disk's values come from its <c>/</c> row, else its shortest path: total
/// is its size, used is total minus available, as <see cref="MacDiskUsageParser"/> does. Returns null when no row is
/// valid.
/// </summary>
public static partial class MacDiskListParser
{
    private const long BlockBytes = 1024;

    public static IReadOnlyList<ServerDiskUsage>? Parse(string? dfOutput, string? mountOutput) =>
        ParseList(dfOutput, mountOutput).Disks;

    /// <summary>
    /// As <see cref="Parse"/>, and whether a <c>/dev/disk</c> row was dropped because it could not be read (SVA-71
    /// PR 2): not a df row, bad numbers, no mount line, or too large to convert. Read-only and system helper volumes
    /// are left out on purpose and not counted.
    /// </summary>
    public static ParsedDiskList ParseList(string? dfOutput, string? mountOutput)
    {
        if (string.IsNullOrWhiteSpace(dfOutput) || string.IsNullOrWhiteSpace(mountOutput))
        {
            return new ParsedDiskList(null, DroppedUnreadableRows: false);
        }

        var dropped = false;
        var mounts = ParseMounts(mountOutput);
        var volumes = new List<Volume>();
        foreach (var rawLine in dfOutput.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var match = DfRowPattern().Match(line);
            if (!match.Success)
            {
                dropped |= line.StartsWith("/dev/disk", StringComparison.Ordinal);
                continue;
            }

            var source = match.Groups["source"].Value;
            var path = match.Groups["path"].Value;
            if (!mounts.TryGetValue((source, path), out var mount)
                || !TryNumber(match.Groups["total"].Value, out var totalBlocks)
                || !TryNumber(match.Groups["available"].Value, out var availableBlocks)
                || !TryNumber(match.Groups["used"].Value, out var usedBlocks)
                || usedBlocks > totalBlocks
                || !TryNumber(match.Groups["capacity"].Value, out var capacity)
                || capacity > 100
                || totalBlocks <= 0
                || availableBlocks > totalBlocks)
            {
                dropped = true;
                continue;
            }

            var key = mount.Type == "apfs" ? "apfs:disk" + match.Groups["container"].Value : "dev:" + source;
            volumes.Add(new Volume(key, path, totalBlocks, availableBlocks, mount.ReadOnly));
        }

        var disks = new List<ServerDiskUsage>();
        foreach (var group in volumes.GroupBy(static volume => volume.Key, StringComparer.Ordinal))
        {
            var members = group.ToList();
            var root = members.FirstOrDefault(static member => member.Path == "/");
            var eligible = members.Where(static member => !member.ReadOnly && !IsSystemHelperPath(member.Path)).ToList();
            var representative = root ?? eligible
                .OrderBy(static member => member.Path.Length)
                .ThenBy(static member => member.Path, StringComparer.Ordinal)
                .FirstOrDefault();
            if (representative is null)
            {
                continue;
            }

            if (ToDisk(representative) is not { } disk)
            {
                dropped = true;
                continue;
            }

            disks.Add(disk);
        }

        return new ParsedDiskList(disks.Count == 0 ? null : disks, dropped);
    }

    private static bool IsSystemHelperPath(string path) =>
        path.StartsWith("/System/Volumes/", StringComparison.Ordinal)
        || path == "/Volumes/Recovery";

    private static ServerDiskUsage? ToDisk(Volume volume)
    {
        var usedBlocks = volume.TotalBlocks - volume.AvailableBlocks;
        try
        {
            checked
            {
                return new ServerDiskUsage(
                    volume.Path,
                    volume.TotalBlocks * BlockBytes,
                    usedBlocks * BlockBytes,
                    (double)usedBlocks / volume.TotalBlocks * 100d,
                    IsSystemDisk: volume.Path == "/");
            }
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static Dictionary<(string Source, string Path), Mount> ParseMounts(string mountOutput)
    {
        var mounts = new Dictionary<(string, string), Mount>();
        foreach (var rawLine in mountOutput.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var on = line.IndexOf(" on ", StringComparison.Ordinal);
            var flagsStart = line.LastIndexOf(" (", StringComparison.Ordinal);
            if (on <= 0 || flagsStart <= on + 4 || !line.EndsWith(')'))
            {
                continue;
            }

            var source = line[..on];
            var path = line[(on + 4)..flagsStart];
            var flags = line[(flagsStart + 2)..^1]
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (flags.Length == 0)
            {
                continue;
            }

            mounts[(source, path)] = new Mount(flags[0], flags.Contains("read-only", StringComparer.Ordinal));
        }

        return mounts;
    }

    private static bool TryNumber(string text, out long value) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    [GeneratedRegex(
        @"^(?<source>/dev/disk(?<container>\d+)(?:s\d+)*)\s+(?<total>\d+)\s+(?<used>\d+)\s+(?<available>\d+)\s+(?<capacity>\d+)%\s+(?<path>/.*)$",
        RegexOptions.CultureInvariant)]
    private static partial Regex DfRowPattern();

    private sealed record Volume(string Key, string Path, long TotalBlocks, long AvailableBlocks, bool ReadOnly);

    private sealed record Mount(string Type, bool ReadOnly);
}
