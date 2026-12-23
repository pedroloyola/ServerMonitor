using ServerMonitor.Collectors.MacOS.Parsing;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Monitoring;

namespace ServerMonitor.Collectors.Tests.MacOS.Parsing;

public sealed class MacDiskUsageParserTests
{
    private const string Header = "Filesystem     1024-blocks      Used  Available Capacity  Mounted on\n";

    // Real "df -P -k /" output from macOS 27.2.1. On APFS "/" is the sealed system
    // volume: Used (13431568) and Capacity (7%) cover that volume only, while
    // 1024-blocks and Available cover the whole container, which is 60.2% full.
    private const string RealApfsRoot =
        Header +
        "/dev/disk3s1s1  482797652  13431568  191920472  7%  /\n";

    private const string ApfsRoot =
        Header +
        "/dev/disk3s1s1   971350180  22334040  400000000      3%    /\n";

    [Fact]
    public void Real_apfs_line_reports_the_container_usage_not_the_system_volume()
    {
        var result = MacDiskUsageParser.Parse(RealApfsRoot);

        Assert.Equal(482797652L * 1024, result.TotalBytes);
        Assert.Equal((482797652L - 191920472L) * 1024, result.UsedBytes);
        Assert.Equal(60.2, result.UsagePercent!.Value, precision: 1);
        Assert.Equal(290877180d / 482797652d * 100d, result.UsagePercent!.Value, precision: 9);
    }

    [Fact]
    public void Used_is_total_minus_available_in_bytes()
    {
        var result = MacDiskUsageParser.Parse(ApfsRoot);

        Assert.Equal(971350180L * 1024, result.TotalBytes);
        Assert.Equal((971350180L - 400000000L) * 1024, result.UsedBytes);
        Assert.Equal(571350180d / 971350180d * 100d, result.UsagePercent!.Value, precision: 9);
    }

    [Fact]
    public void Capacity_column_is_validated_but_is_not_the_source_of_the_value()
    {
        var output = Header + "/dev/disk1  1000000 900000 100000 12% /\n";

        Assert.Equal(90d, MacDiskUsageParser.Parse(output).UsagePercent!.Value, precision: 9);
    }

    [Fact]
    public void Non_apfs_row_where_used_and_available_add_up_gives_the_same_value_as_before()
    {
        // used + available == total: the old Used column and the new total - available agree.
        var output = Header + "/dev/disk1  1000000 750000 250000 75% /\n";

        var result = MacDiskUsageParser.Parse(output);

        Assert.Equal(1000000L * 1024, result.TotalBytes);
        Assert.Equal(750000L * 1024, result.UsedBytes);
        Assert.Equal(75d, result.UsagePercent!.Value, precision: 9);
    }

    [Fact]
    public void Nearly_full_container_is_critical_even_when_the_system_volume_looks_small()
    {
        // The sealed system volume reports 3% used, but only 2% of the container is free.
        var output = Header + "/dev/disk3s1s1  482797652  13431568  9655953  3%  /\n";
        var disk = MacDiskUsageParser.Parse(output);
        Assert.True(disk.UsagePercent > 97d);

        var snapshot = new ServerMetricsSnapshot
        {
            ServerId = Guid.NewGuid(),
            CollectedAt = DateTimeOffset.UnixEpoch,
            DiskUsedBytes = disk.UsedBytes,
            DiskTotalBytes = disk.TotalBytes,
            DiskUsagePercent = disk.UsagePercent
        };

        Assert.Equal(ServerHealth.Critical, HealthEvaluator.EvaluateFromMetrics(snapshot));
    }

    [Fact]
    public void Empty_container_is_zero_and_full_container_is_one_hundred()
    {
        Assert.Equal(0d, MacDiskUsageParser.Parse(Header + "/dev/disk1 1000 0 1000 0% /\n").UsagePercent!.Value, precision: 9);
        Assert.Equal(100d, MacDiskUsageParser.Parse(Header + "/dev/disk1 1000 10 0 1% /\n").UsagePercent!.Value, precision: 9);
    }

    [Fact]
    public void Wrapped_filesystem_name_is_still_parsed()
    {
        var output =
            Header +
            "/dev/a-very-long-filesystem-name-that-wraps\n" +
            "   1000000 100000 400000 10% /\n";

        Assert.Equal(60d, MacDiskUsageParser.Parse(output).UsagePercent!.Value, precision: 9);
    }

    [Fact]
    public void Non_root_mount_is_ignored()
    {
        var output = Header + "/dev/disk2  1000000 500000 500000 50% /Volumes/External\n";
        Assert.Equal(MacDiskUsageResult.Empty, MacDiskUsageParser.Parse(output));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Filesystem 1024-blocks Used Available Capacity Mounted on\n")] // header only
    [InlineData("Filesystem 1024-blocks Used Available Capacity Mounted on\n/dev/disk1 1000 500 500 fifty% /\n")]
    [InlineData("Filesystem 1024-blocks Used Available Capacity Mounted on\n/dev/disk1 1000 500 500 150% /\n")]
    [InlineData("Filesystem 1024-blocks Used Available Capacity Mounted on\n/dev/disk1 1000 500 500 -5% /\n")]
    [InlineData("Filesystem 1024-blocks Used Available Capacity Mounted on\n/dev/disk1 1000 2000 0 50% /\n")] // used > total
    [InlineData("Filesystem 1024-blocks Used Available Capacity Mounted on\n/dev/disk1 1000 500 500 50 /\n")] // capacity missing %
    [InlineData("Filesystem 1024-blocks Used Available Capacity Mounted on\n/dev/disk1 1000 500 1001 50% /\n")] // available > total
    [InlineData("Filesystem 1024-blocks Used Available Capacity Mounted on\n/dev/disk1 1000 500 -1 50% /\n")] // negative available
    [InlineData("Filesystem 1024-blocks Used Available Capacity Mounted on\n/dev/disk1 1000 500 many 50% /\n")] // available not a number
    [InlineData("Filesystem 1024-blocks Used Available Capacity Mounted on\n/dev/disk1 1000 -1 500 50% /\n")] // negative used
    [InlineData("Filesystem 1024-blocks Used Available Capacity Mounted on\n/dev/disk1 1000 some 500 50% /\n")] // used not a number
    [InlineData("Filesystem 1024-blocks Used Available Capacity Mounted on\n/dev/disk1 0 0 0 0% /\n")] // zero total
    [InlineData("Filesystem 1024-blocks Used Available Capacity Mounted on\n1000 500 500 50% /\n")] // too few tokens
    public void Malformed_input_is_empty(string? input)
    {
        Assert.Equal(MacDiskUsageResult.Empty, MacDiskUsageParser.Parse(input));
    }

    [Fact]
    public void Total_that_overflows_bytes_is_empty()
    {
        var output = Header + $"/dev/disk1 {long.MaxValue / 512} 1 1 1% /\n";
        Assert.Equal(MacDiskUsageResult.Empty, MacDiskUsageParser.Parse(output));
    }

    [Fact]
    public void Large_volumes_are_supported()
    {
        var output = Header + "/dev/disk1  1000000000 400000000 600000000 40% /\n";
        Assert.Equal(1000000000L * 1024, MacDiskUsageParser.Parse(output).TotalBytes);
    }
}
