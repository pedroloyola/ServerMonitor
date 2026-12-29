namespace ServerMonitor.Infrastructure.Collectors.Linux;

internal static class LinuxMetricsCommandCatalog
{
    internal const string CpuStat = "cat /proc/stat";
    internal const string MemInfo = "cat /proc/meminfo";
    internal const string RootFileSystem = "LC_ALL=C df -P -B1 /";
    internal const string Uptime = "cat /proc/uptime";
    internal const string Hostname = "cat /proc/sys/kernel/hostname";
    internal const string OsRelease = "cat /etc/os-release";

    // The 1, 5 and 15 minute load averages are the first three fields.
    internal const string LoadAverage = "cat /proc/loadavg";

    // SVA-71: every real local disk, run last, under its own short limit (see SshNetSession). The fixed type list
    // leaves out memory, overlay, image, pseudo and network filesystems before df reads them; -l also drops network
    // disks, and -T adds the type column. `timeout 3` ends a df that blocks on a mount before our own limit fires.
    // GNU df already counts a filesystem mounted at several paths (bind mounts, btrfs subvolumes) once.
    internal const string DiskList =
        "LC_ALL=C timeout 3 df -P -B1 -l -T -t ext2 -t ext3 -t ext4 -t xfs -t btrfs -t zfs -t f2fs -t bcachefs -t jfs -t vfat -t exfat -t ntfs3 -t fuseblk";

    internal static IReadOnlyList<string> All { get; } = Array.AsReadOnly(
    [
        CpuStat,
        MemInfo,
        RootFileSystem,
        Uptime,
        Hostname,
        OsRelease,
        LoadAverage,
        DiskList
    ]);
}
