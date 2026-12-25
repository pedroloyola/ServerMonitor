using ServerMonitor.App.Controls;

namespace ServerMonitor.App.Tests.Controls;

/// <summary>UI.3: the History chart's axis/grid layout (Figma 112:2298) is pure and decided here, not in the canvas.</summary>
public sealed class HistoryChartAxisLayoutTests
{
    [Fact]
    public void GridLines_AreTheThreeFigmaLines_100_50_0()
    {
        Assert.Equal(new[] { 0d, 49d, 98d }, HistoryChartAxisLayout.GridLineYs(98));
        Assert.Empty(HistoryChartAxisLayout.GridLineYs(0));
    }

    [Fact]
    public void XLabels_AreCentredOnTheirRealPosition_AndStayInsideThePlot()
    {
        const double plot = 774;
        const double label = 30;

        Assert.Equal(0, HistoryChartAxisLayout.XLabelLeft(0, label, plot));                          // start: left edge
        Assert.Equal(plot * 0.375 - label / 2, HistoryChartAxisLayout.XLabelLeft(0.375, label, plot)); // centred on the mark
        Assert.Equal(plot - label, HistoryChartAxisLayout.XLabelLeft(1, label, plot));                // end: right edge
        Assert.Equal(plot - label, HistoryChartAxisLayout.XLabelLeft(1.4, label, plot));              // clamped
        Assert.Equal(0, HistoryChartAxisLayout.XLabelLeft(0.5, label, 0));
    }

    [Fact]
    public void YLabels_AreCentredOnTheirGridLine()
    {
        Assert.Equal(0, HistoryChartAxisLayout.YLabelTop(0, 3, 14, 98));   // "100" below the top line (Figma 112:2306)
        Assert.Equal(42, HistoryChartAxisLayout.YLabelTop(1, 3, 14, 98));
        Assert.Equal(91, HistoryChartAxisLayout.YLabelTop(2, 3, 14, 98));
    }

    [Fact]
    public void YLabels_FitAtTheFigmaSize_AndNotOnceTheyOutgrowThePlot()
    {
        Assert.True(HistoryChartAxisLayout.YLabelsFit(3, 14, 98));    // 100 %: 0-14, 42-56, 91-105
        Assert.True(HistoryChartAxisLayout.YLabelsFit(3, 32, 98));    // 0-32, 33-65, 82-114: still apart
        Assert.False(HistoryChartAxisLayout.YLabelsFit(3, 34, 98));   // ~225 %: "50" (32-66) would sit on "100" (0-34)
        Assert.True(HistoryChartAxisLayout.YLabelsFit(2, 34, 98));    // only two labels: they keep apart
        Assert.True(HistoryChartAxisLayout.YLabelsFit(1, 34, 98));
        Assert.True(HistoryChartAxisLayout.YLabelsFit(0, 34, 98));
    }

    [Fact]
    public void CompactLabels_OnlyBelowTheThreshold_AndOnlyWhenProvided()
    {
        IReadOnlyList<string> full = ["a", "b", "c", "d", "e"];
        IReadOnlyList<string> compact = ["a", "c", "e"];

        Assert.Same(compact, HistoryChartAxisLayout.ChooseXLabels(400, full, compact, 480));
        Assert.Same(full, HistoryChartAxisLayout.ChooseXLabels(480, full, compact, 480));
        Assert.Same(full, HistoryChartAxisLayout.ChooseXLabels(400, full, [], 480));
        Assert.Empty(HistoryChartAxisLayout.ChooseXLabels<string>(400, null, null, 480));
    }
}
