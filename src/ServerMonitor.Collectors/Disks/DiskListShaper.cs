using System.Globalization;
using System.Text;
using ServerMonitor.Core.Models;

namespace ServerMonitor.Collectors.Disks;

/// <summary>
/// Turns the disks a list parser read into the snapshot's <see cref="ServerMetricsSnapshot.Disks"/> (SVA-71). A mount
/// path is remote text: control, format (bidi) and separator characters are removed, and a path longer than
/// <see cref="MaximumPathLength"/> is shortened from its start, keeping the row. The system disk (<c>/</c>) is added
/// from the separate root reading only when absent, preserving the aggregate for a ZFS root pool. Over <see cref="MaximumDisks"/>, the system disk and the fullest others are kept. The
/// result is the system disk first, then by path; null when there is no list or no valid row in it.
/// </summary>
public static class DiskListShaper
{
    public const int MaximumDisks = 32;

    public const int MaximumPathLength = 256;

    private const string Ellipsis = "…";

    public static IReadOnlyList<ServerDiskUsage>? Shape(
        IReadOnlyList<ServerDiskUsage>? rows,
        long? rootTotalBytes,
        long? rootUsedBytes,
        double? rootUsagePercent)
    {
        if (rows is null || rows.Count == 0)
        {
            return null;
        }

        // Key by the original path. Distinct mounts can have identical shortened display text.
        var byPath = new Dictionary<string, ServerDiskUsage>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (!IsValid(row))
            {
                continue;
            }

            var path = Clean(row.Path);
            if (path.Length == 0)
            {
                continue;
            }

            var isSystem = row.Path == "/";
            byPath[row.Path] = row with { Path = path, IsSystemDisk = isSystem };
        }

        if (byPath.Count == 0)
        {
            return null;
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
        return result;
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
