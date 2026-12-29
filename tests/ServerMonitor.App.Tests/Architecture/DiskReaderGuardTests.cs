using System.Text.RegularExpressions;

namespace ServerMonitor.App.Tests.Architecture;

/// <summary>
/// SVA-71 PR 3a: no screen, view model or service of the app reads the system disk's own snapshot fields
/// (<c>DiskUsagePercent</c>, <c>DiskUsedBytes</c>, <c>DiskTotalBytes</c>) on its own. Every reader goes through
/// <c>DiskReadings.Effective</c> (or <c>HealthPercent</c>), so the disk the card, the rows, compact mode, the detail page,
/// the overview, the widget and the history page show is one value. The QA catalogues only build snapshots and are
/// out of the release build; a property named the same on another type (the widget's wire state) is written, not read.
/// </summary>
public sealed partial class DiskReaderGuardTests
{
    [Fact]
    public void No_app_source_reads_the_system_disk_fields_directly()
    {
        var offenders = new List<string>();
        foreach (var file in AppSourceTree.Files(".cs").Where(path => !path.StartsWith("Qa/", StringComparison.Ordinal)))
        {
            var code = AppSourceTree.CodeWithoutComments(file);
            offenders.AddRange(DirectRead().Matches(code).Select(match => $"{file}: {match.Value.Trim()}"));
        }

        foreach (var file in AppSourceTree.Files(".xaml").Where(path => !path.StartsWith("Qa/", StringComparison.Ordinal)))
        {
            var xaml = File.ReadAllText(AppSourceTree.Full(file));
            offenders.AddRange(XamlBinding().Matches(xaml).Select(match => $"{file}: {match.Value}"));
        }

        Assert.True(offenders.Count == 0, "Read the disk through DiskReadings.Effective:\n" + string.Join('\n', offenders));
    }

    [Fact]
    public void The_guard_sees_a_direct_read()
    {
        Assert.Matches(DirectRead(), "var x = snapshot?.DiskUsagePercent;");
        Assert.Matches(DirectRead(), "BytesOf(s.DiskUsedBytes, s.DiskTotalBytes)");
        Assert.Matches(DirectRead(), "if (snapshot is { DiskUsagePercent: { } percent })");
        Assert.DoesNotMatch(DirectRead(), "DiskUsagePercent = Normalize(disk?.UsagePercent),");
        Assert.Matches(XamlBinding(), "Text=\"{x:Bind Card.MetricsSnapshot.DiskUsagePercent}\"");
    }

    // A member access (".DiskUsagePercent", "?.DiskUsedBytes") or a property pattern ("{ DiskTotalBytes: ... }").
    [GeneratedRegex(@"\??\.\s*Disk(?:UsagePercent|UsedBytes|TotalBytes)\b|[{,]\s*Disk(?:UsagePercent|UsedBytes|TotalBytes)\s*:")]
    private static partial Regex DirectRead();

    [GeneratedRegex(@"\.Disk(?:UsagePercent|UsedBytes|TotalBytes)\b")]
    private static partial Regex XamlBinding();
}
