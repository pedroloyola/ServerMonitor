using ServerMonitor.App.Views;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// SVA-21 PR A. The theme items' one fixed width: never under the design's 88, else the icon, the gap, the widest Medium
/// label and the side room, rounded up to a whole DIP; anything but a finite positive label width gives 88.
/// </summary>
public sealed class SettingsThemeItemLayoutTests
{
    [Theory]
    [InlineData(40, 88)]   // 100 %: "Sistema" in Medium 11 is about 40, well inside the design width
    [InlineData(45, 88)]   // 45 + 19 + 24 = 88 exactly
    [InlineData(45.2, 89)] // rounded up, never down
    [InlineData(80, 123)]  // 200 %
    [InlineData(90.4, 134)]
    public void TheWidth_IsTheWidestLabelPlusItsChrome_AndNeverUnder88(double label, double expected)
    {
        Assert.Equal(expected, SettingsThemeItemLayout.Width(label));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(0)]
    [InlineData(-5)]
    public void AnUnmeasuredLabel_GivesTheDesignWidth(double label)
    {
        Assert.Equal(SettingsThemeItemLayout.MinimumWidth, SettingsThemeItemLayout.Width(label));
    }

    [Fact]
    public void AFractionalReMeasure_NeverMovesTheWidth()
    {
        Assert.Equal(SettingsThemeItemLayout.Width(80.1), SettingsThemeItemLayout.Width(80.9));
    }

    [Fact]
    public void TheChrome_IsTheIconTheGapAndBothSides()
    {
        Assert.Equal(88, SettingsThemeItemLayout.MinimumWidth);
        Assert.Equal(19, SettingsThemeItemLayout.IconAndGap);
        Assert.Equal(43, SettingsThemeItemLayout.IconAndGap + (2 * SettingsThemeItemLayout.SidePadding));
    }
}
