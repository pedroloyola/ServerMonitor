namespace ServerMonitor.Infrastructure.Collectors.MacOS;

/// <summary>
/// The fixed, code-controlled catalog of macOS metric commands. No user,
/// configuration or UI value is ever concatenated into these strings. All are
/// part of the macOS base system (no Homebrew, no GNU coreutils, BSD userland).
/// </summary>
internal static class MacOsMetricsCommandCatalog
{
    // top self-samples: -l 2 takes two samples ~1s apart; -n 0 omits the
    // process list. The second "CPU usage:" line reflects the interval.
    internal const string CpuTop = "top -l 2 -n 0";
    internal const string VmStat = "vm_stat";
    internal const string PhysicalMemory = "sysctl -n hw.memsize";
    // BSD df: -k reports 1024-byte blocks (no GNU -B); -P is the POSIX format.
    internal const string RootFileSystem = "df -P -k /";
    internal const string BootTime = "sysctl -n kern.boottime";
    internal const string Hostname = "hostname";
    internal const string SwVers = "sw_vers";

    // One exec, two lines: "{ 1.23 1.45 1.67 }", then the logical CPU count the load is read against.
    internal const string LoadAverage = "sysctl -n vm.loadavg hw.logicalcpu";

    // SVA-71: every local disk (-l leaves out network disks), run last, then the mount table for the read-only flag.
    // Both share one short limit (see SshNetSession): macOS has no `timeout`, so that limit is what ends a df that
    // blocks on a dead share.
    internal const string DiskList = "df -P -k -l";
    internal const string MountList = "mount";

    internal static IReadOnlyList<string> All { get; } = Array.AsReadOnly(
    [
        CpuTop,
        VmStat,
        PhysicalMemory,
        RootFileSystem,
        BootTime,
        Hostname,
        SwVers,
        LoadAverage,
        DiskList,
        MountList
    ]);
}
