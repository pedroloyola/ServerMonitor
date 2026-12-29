namespace ServerMonitor.Core.Models;

/// <summary>
/// One local disk of a server, as read by the disk list (SVA-71). <see cref="Path"/> is where it is mounted, as remote
/// text already cleaned for display (no control or bidi characters, at most 256 characters); it is for the screen only
/// and never goes into the widget file or the history. <see cref="IsSystemDisk"/> marks the disk mounted at <c>/</c>.
/// </summary>
public sealed record ServerDiskUsage(
    string Path,
    long TotalBytes,
    long UsedBytes,
    double UsagePercent,
    bool IsSystemDisk);
