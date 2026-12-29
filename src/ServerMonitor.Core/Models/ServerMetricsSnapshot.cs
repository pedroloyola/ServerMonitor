namespace ServerMonitor.Core.Models;

public sealed record ServerMetricsSnapshot
{
    public required Guid ServerId { get; init; }

    public required DateTimeOffset CollectedAt { get; init; }

    public double? CpuUsagePercent { get; init; }

    public long? MemoryUsedBytes { get; init; }

    public long? MemoryTotalBytes { get; init; }

    public double? MemoryUsagePercent { get; init; }

    public long? DiskUsedBytes { get; init; }

    public long? DiskTotalBytes { get; init; }

    public double? DiskUsagePercent { get; init; }

    /// <summary>
    /// Every local disk the disk list read (SVA-71), the system disk first, then by path; null when the list was not
    /// read this time (it failed, timed out or gave no valid row), never an empty list for that. The three disk fields
    /// above stay the system disk's own reading, whatever this holds.
    /// </summary>
    public IReadOnlyList<ServerDiskUsage>? Disks { get; init; }

    /// <summary>
    /// How the disk list ended in this collection (SVA-71 PR 2). Read by the metrics store to tell a removed disk from
    /// a list that was only partial or missing; the store's snapshot keeps the collection's value.
    /// </summary>
    public DiskListStatus DiskListStatus { get; init; }

    public TimeSpan? Uptime { get; init; }

    public string? Hostname { get; init; }

    public string? OperatingSystemName { get; init; }

    public string? OperatingSystemVersion { get; init; }

    /// <summary>The 1 minute load average; null when unknown, never 0 for a missing reading.</summary>
    public double? LoadAverage1 { get; init; }

    public double? LoadAverage5 { get; init; }

    public double? LoadAverage15 { get; init; }

    /// <summary>The CPUs the load is measured against (online CPUs on Linux, hw.logicalcpu on macOS).</summary>
    public int? LogicalCpuCount { get; init; }

    public bool HasAnyData =>
        CpuUsagePercent is not null ||
        LoadAverage1 is not null ||
        MemoryTotalBytes is not null ||
        DiskTotalBytes is not null ||
        Uptime is not null ||
        !string.IsNullOrWhiteSpace(Hostname) ||
        !string.IsNullOrWhiteSpace(OperatingSystemName) ||
        !string.IsNullOrWhiteSpace(OperatingSystemVersion);
}
