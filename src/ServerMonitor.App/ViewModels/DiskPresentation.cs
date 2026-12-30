using ServerMonitor.App.Services;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Monitoring;

namespace ServerMonitor.App.ViewModels;

/// <summary>
/// SVA-71: how the disks of one snapshot are named and ordered on screen. A disk that stays from an earlier collection is
/// shown and counted like the others. Names and paths are for the screen only: they never go into the widget file or the
/// history.
/// </summary>
public static class DiskPresentation
{
    /// <summary>Two or more disks: only then the card says which disk it shows and the page lists them.</summary>
    public static bool HasSeveral(ServerMetricsSnapshot? snapshot) => snapshot?.Disks is { Count: >= 2 };

    /// <summary>The list's order: the system disk first, the others by path.</summary>
    public static IReadOnlyList<ServerDiskUsage> Ordered(IReadOnlyList<ServerDiskUsage>? disks) =>
        disks is null
            ? []
            : [.. disks.OrderByDescending(static disk => disk.IsSystemDisk).ThenBy(static disk => disk.Path, StringComparer.Ordinal)];

    /// <summary>A list row's name: "Disco do sistema", or the last folder of the path (the row shows the path as well).</summary>
    public static string RowName(ServerDiskUsage disk, ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(localization);
        return disk.IsSystemDisk ? SystemDiskName(localization) : LastFolder(disk.Path);
    }

    /// <summary>
    /// A disk's name where its path is not next to it (the Disco card, the overview): the row's name, or the full path when
    /// another listed disk ends in the same folder ("/srv/data" and "/mnt/data").
    /// </summary>
    public static string Name(ServerDiskUsage disk, IReadOnlyList<ServerDiskUsage> disks, ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(disks);
        var name = RowName(disk, localization);
        return !disk.IsSystemDisk && disks.Any(other =>
                !other.IsSystemDisk
                && !string.Equals(other.Path, disk.Path, StringComparison.Ordinal)
                && string.Equals(LastFolder(other.Path), name, StringComparison.Ordinal))
            ? disk.Path
            : name;
    }

    /// <summary>The name of the disk the snapshot's one reading comes from; null with fewer than two disks.</summary>
    public static string? ShownDiskName(ServerMetricsSnapshot? snapshot, ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(localization);
        if (!HasSeveral(snapshot))
        {
            return null;
        }

        return DiskReadings.Effective(snapshot)?.Disk is { } disk
            ? Name(disk, snapshot!.Disks!, localization)
            : SystemDiskName(localization);
    }

    /// <summary>The full path of that disk for a screen reader; null when its name already says it or is the system disk.</summary>
    public static string? ShownDiskPath(ServerMetricsSnapshot? snapshot, ILocalizationService localization) =>
        HasSeveral(snapshot)
        && DiskReadings.Effective(snapshot)?.Disk is { IsSystemDisk: false } disk
        && !string.Equals(disk.Path, Name(disk, snapshot!.Disks!, localization), StringComparison.Ordinal)
            ? disk.Path
            : null;

    private static string SystemDiskName(ILocalizationService localization) => localization.GetString("DiskNameSystem");

    private static string LastFolder(string path)
    {
        var trimmed = path.TrimEnd('/');
        var folder = trimmed[(trimmed.LastIndexOf('/') + 1)..];
        return string.IsNullOrWhiteSpace(folder) ? path : folder;
    }
}
