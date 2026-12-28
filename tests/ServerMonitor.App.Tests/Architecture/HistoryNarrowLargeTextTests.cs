using ServerMonitor.App.Views;

namespace ServerMonitor.App.Tests.Architecture;

/// <summary>
/// History at 225 % in the narrowest window (560): "30 dias" keeps its last letter and the period keeps its last digit.
/// </summary>
public sealed class HistoryNarrowLargeTextTests
{
    // 1 h, 6 h, 24 h, 7 dias, 30 dias in Medium at 225 % (rounded up from the font's advance widths).
    private static readonly double[] LargeLabels = [41, 41, 57, 76, 92];

    // A 560 window: 544 of client area, the 80 icon rail, 24 of page padding on each side, then the track's own 24.
    private const double NarrowestRoom = 544 - 80 - 48 - HistoryRangeLayout.TrackPaddingAndGaps;

    [Fact]
    public void AtTheNarrowestWindow_EveryLabelFitsItsItem_AndTheItemsFillTheTrack()
    {
        Assert.True(NarrowestRoom / 5 < LargeLabels[4]); // an equal share cuts "30 dias", whatever the padding

        var widths = HistoryRangeLayout.ItemWidths(NarrowestRoom, LargeLabels, HistoryPage.RangeItemSidePadding(2.25), 2.25);

        Assert.NotNull(widths);
        Assert.Equal(NarrowestRoom, widths.Sum(), 5);
        Assert.All(widths.Zip(LargeLabels), x => Assert.True(x.First >= x.Second + 8));
    }

    [Theory]
    [InlineData(1, 392)]     // 100 %: the design's equal items, whatever the labels
    [InlineData(2.25, 727)]  // enough room for every label in an equal share
    [InlineData(2.25, 200)]  // not even the labels alone fit
    [InlineData(2.25, double.NaN)]
    [InlineData(2.25, -10)]
    public void Otherwise_TheItemsStayEqual(double scale, double room) =>
        Assert.Null(HistoryRangeLayout.ItemWidths(room, LargeLabels, HistoryPage.RangeItemSidePadding(scale), scale));

    [Fact]
    public void LabelsNotMeasuredYet_KeepTheItemsEqual()
    {
        Assert.Null(HistoryRangeLayout.ItemWidths(392, [], 4, 2.25));
        Assert.Null(HistoryRangeLayout.ItemWidths(392, [41, 41, 57, 76, 0], 4, 2.25));
    }

    [Fact]
    public void ThePage_SizesTheRangeItemsByTheirLabels()
    {
        var code = AppSourceTree.CodeWithoutComments("Views/HistoryPage.xaml.cs");
        Assert.Contains("SizeRangeItems(scale, side);", code, StringComparison.Ordinal);
        Assert.Contains("HistoryRangeLabels.Widths(RangeItems.Children.OfType<RadioButton>())", code, StringComparison.Ordinal);
        Assert.Contains("HistoryRangeLayout.ItemWidths(", code, StringComparison.Ordinal);
        Assert.Contains("RangeItems.ColumnDefinitions[i].Width = new GridLength(widths is null ? 1 : widths[i], GridUnitType.Star);", code, StringComparison.Ordinal);
        Assert.Contains("items[i].MinWidth = widths is null ? RangeItemMinWidth : 0;", code, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePeriod_HasABoundedWidth_SoItWraps()
    {
        var page = AppSourceTree.LoadXaml("Views/HistoryPage.xaml");
        var period = page.Descendants().Single(e => (string?)e.Attribute("Text") == "{Binding PeriodFooter}");
        Assert.Equal("Wrap", (string?)period.Attribute("TextWrapping"));

        // A horizontal StackPanel or an Auto column offers endless width: the text would never wrap.
        var row = period.Parent!;
        Assert.Equal("Grid", row.Name.LocalName);
        var columns = row.Elements().Single(e => e.Name.LocalName == "Grid.ColumnDefinitions").Elements().ToList();
        Assert.Equal("*", (string?)columns[(int)period.Attribute("Grid.Column")!].Attribute("Width"));
    }
}
