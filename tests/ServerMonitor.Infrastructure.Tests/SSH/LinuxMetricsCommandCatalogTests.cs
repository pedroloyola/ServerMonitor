using ServerMonitor.Infrastructure.Collectors.Linux;

namespace ServerMonitor.Infrastructure.Tests.SSH;

public sealed class LinuxMetricsCommandCatalogTests
{
    [Fact]
    public void Catalog_contains_only_the_eight_reviewed_literal_commands()
    {
        Assert.Equal(
            [
                "cat /proc/stat",
                "cat /proc/meminfo",
                "LC_ALL=C df -P -B1 /",
                "cat /proc/uptime",
                "cat /proc/sys/kernel/hostname",
                "cat /etc/os-release",
                "cat /proc/loadavg",
                "LC_ALL=C timeout 3 df -P -B1 -l -T -t ext2 -t ext3 -t ext4 -t xfs -t btrfs -t zfs -t f2fs -t bcachefs -t jfs -t vfat -t exfat -t ntfs3 -t fuseblk"
            ],
            LinuxMetricsCommandCatalog.All);
    }
}
