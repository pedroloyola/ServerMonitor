using System.Globalization;
using System.Text;
using ServerMonitor.Collectors.Linux.Parsing;
using ServerMonitor.Core.Models;

namespace ServerMonitor.Collectors.Disks;

/// <summary>
/// Turns the disks a list parser read into the snapshot's <see cref="ServerMetricsSnapshot.Disks"/> (SVA-71). A mount
/// path is remote text: control, format (bidi) and separator characters are removed, and a path longer than
/// <see cref="MaximumPathLength"/> is shortened from its start, keeping the row. The system disk (<c>/</c>) is added
/// from the separate root reading only when absent, preserving the aggregate for a ZFS root pool. The host files a
/// container runtime mounts into a container (<c>/etc/hosts</c>, <c>/etc/hostname</c>, <c>/etc/resolv.conf</c>) are
/// left out. Over <see cref="MaximumDisks"/>, the system disk and the fullest others are kept. The
/// result is the system disk first, then by path; null when there is no list or no valid row in it.
/// </summary>
public static class DiskListShaper
{
    public const int MaximumDisks = 32;

    public const int MaximumPathLength = 256;

    private const string Ellipsis = "…";

    /// <summary>
    /// Files a container runtime bind-mounts from the host into a container with an overlay root (SVA-71 PR 2). df
    /// shows the host's disk at each of them, which is not a disk of this server.
    /// </summary>
    private static readonly HashSet<string> ContainerHostFiles = new(StringComparer.Ordinal)
    {
        "/etc/hosts", "/etc/hostname", "/etc/resolv.conf"
    };

    public static IReadOnlyList<ServerDiskUsage>? Shape(
        IReadOnlyList<ServerDiskUsage>? rows,
        long? rootTotalBytes,
        long? rootUsedBytes,
        double? rootUsagePercent) =>
        ShapeList(rows, rootTotalBytes, rootUsedBytes, rootUsagePercent).Disks;

    /// <summary>
    /// As <see cref="Shape"/>, and whether the result still holds every disk the rows named
    /// (<see cref="ShapedDiskList.IsWhole"/>): false when an invalid row was dropped or the list was cut to
    /// <see cref="MaximumDisks"/>. The container host files are never disks, so leaving them out keeps it whole.
    /// </summary>
    public static ShapedDiskList ShapeList(
        IReadOnlyList<ServerDiskUsage>? rows,
        long? rootTotalBytes,
        long? rootUsedBytes,
        double? rootUsagePercent)
    {
        if (rows is null || rows.Count == 0)
        {
            return new ShapedDiskList(null, IsWhole: false);
        }

        var isWhole = true;

        // Key by the original path. Distinct mounts can have identical shortened display text.
        var byPath = new Dictionary<string, ServerDiskUsage>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (ContainerHostFiles.Contains(row.Path))
            {
                continue;
            }

            if (!IsValid(row))
            {
                isWhole = false;
                continue;
            }

            var path = Clean(row.Path);
            if (path.Length == 0)
            {
                isWhole = false;
                continue;
            }

            var isSystem = row.Path == "/";
            byPath[row.Path] = row with { Path = path, IsSystemDisk = isSystem };
        }

        if (byPath.Count == 0)
        {
            return new ShapedDiskList(null, IsWhole: false);
        }

        if (rootTotalBytes is { } total && rootUsedBytes is { } used && rootUsagePercent is { } percent)
        {
            var root = new ServerDiskUsage("/", total, used, percent, IsSystemDisk: true);
            if (IsValid(root))
            {
                byPath.TryAdd("/", root);
            }
        }

        var system = byPath.TryGetValue("/", out var systemDisk) ? systemDisk : null;
        var others = byPath.Values.Where(static disk => !disk.IsSystemDisk);
        var room = system is null ? MaximumDisks : MaximumDisks - 1;
        if (byPath.Count - (system is null ? 0 : 1) > room)
        {
            isWhole = false;
        }

        var kept = others
            .OrderByDescending(static disk => disk.UsagePercent)
            .ThenBy(static disk => disk.Path, StringComparer.Ordinal)
            .Take(room)
            .OrderBy(static disk => disk.Path, StringComparer.Ordinal);

        var result = new List<ServerDiskUsage>(MaximumDisks);
        if (system is not null)
        {
            result.Add(system);
        }

        result.AddRange(kept);
        return new ShapedDiskList(result, isWhole);
    }

    /// <summary>
    /// The snapshot's disk list and its <see cref="DiskListStatus"/> (SVA-71 PR 2), from what the parser read and how
    /// the list ended remotely. Only a remote <see cref="DiskListStatus.Complete"/> list with every row read and nothing
    /// cut stays complete; a list with no valid row is <see cref="DiskListStatus.Failed"/>. A list with no remote
    /// status (an older source) is <see cref="DiskListStatus.Partial"/>, so it never removes a disk.
    /// </summary>
    public static (IReadOnlyList<ServerDiskUsage>? Disks, DiskListStatus Status) Read(
        ParsedDiskList parsed,
        DiskListStatus remoteStatus,
        long? rootTotalBytes,
        long? rootUsedBytes,
        double? rootUsagePercent)
    {
        ArgumentNullException.ThrowIfNull(parsed);
        var shaped = ShapeList(parsed.Disks, rootTotalBytes, rootUsedBytes, rootUsagePercent);
        if (shaped.Disks is null)
        {
            // df answered but gave nothing usable; any other status already says why there is no list.
            return (null, remoteStatus is DiskListStatus.Complete or DiskListStatus.Partial
                ? DiskListStatus.Failed
                : remoteStatus);
        }

        var status = remoteStatus == DiskListStatus.Complete && shaped.IsWhole && !parsed.DroppedUnreadableRows
            ? DiskListStatus.Complete
            : DiskListStatus.Partial;
        return (shaped.Disks, status);
    }

    /// <summary>Removes characters that could hide or reorder text and shortens an overlong path from its start.</summary>
    public static string Clean(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(path.Length);
        foreach (var rune in path.EnumerateRunes())
        {
            if (!IsDisallowed(rune))
            {
                builder.Append(rune.ToString());
            }
        }

        var clean = builder.ToString();
        if (clean.Length <= MaximumPathLength)
        {
            return clean;
        }

        // Keep the end: the last folders tell disks apart. Never start inside a surrogate pair.
        var start = clean.Length - (MaximumPathLength - Ellipsis.Length);
        if (char.IsLowSurrogate(clean[start]))
        {
            start++;
        }

        return Ellipsis + clean[start..];
    }

    private static bool IsValid(ServerDiskUsage disk) =>
        disk.TotalBytes > 0
        && disk.UsedBytes >= 0
        && disk.UsedBytes <= disk.TotalBytes
        && double.IsFinite(disk.UsagePercent)
        && disk.UsagePercent is >= 0 and <= 100;

    private static bool IsDisallowed(Rune rune)
    {
        var category = Rune.GetUnicodeCategory(rune);
        return category is UnicodeCategory.Control
            or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator
            or UnicodeCategory.Surrogate
            or UnicodeCategory.PrivateUse
            or UnicodeCategory.OtherNotAssigned;
    }
}

/// <summary>The shaped disk list and whether it still names every disk its rows did (SVA-71 PR 2).</summary>
public sealed record ShapedDiskList(IReadOnlyList<ServerDiskUsage>? Disks, bool IsWhole);
