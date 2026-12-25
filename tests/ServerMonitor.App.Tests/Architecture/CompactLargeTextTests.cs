using System.Xml.Linq;
using ServerMonitor.App.Controls.Primitives;

namespace ServerMonitor.App.Tests.Architecture;

/// <summary>
/// SVA-73 (Figma 05 sec. 15b, 373:474): Compact at a larger Windows text size. The metric band keeps today's line while
/// every label and value fits on it and puts all three labels above their values together when one does not (373:521);
/// the gap narrows from 16 to 8 only when 16 leaves a column too narrow. The values are never cut: each line reserves
/// "100%" and the value never trims; a cut label ends with an ellipsis and shows its tooltip. The summary splits onto two
/// lines only when both texts do not fit on one.
/// </summary>
public sealed class CompactLargeTextTests
{
    private static readonly XNamespace PrimitivesNs = "using:ServerMonitor.App.Controls.Primitives";

    private static string? Attr(XElement e, string name) => (string?)e.Attribute(name);

    private static CompactMetricsMath.Need[] Three(double inline, double stacked) =>
        [new(inline, stacked), new(inline, stacked), new(inline, stacked)];

    [Fact]
    public void TheBand_KeepsTodaysLine_WhileEveryLineFits()
    {
        // 100 %: the 296 band (320 - 2 x 12) gives three 88 columns at gap 16, exactly the 3 x * Grid it replaces.
        var decision = CompactMetricsMath.Decide(Three(70, 40), 296, 3, 16, 8);
        Assert.False(decision.Stacked);
        Assert.Equal(16, decision.Gap);
        Assert.Equal(88, decision.ColumnWidth);
        // Exactly the column still fits (the 0.5 is layout rounding).
        Assert.False(CompactMetricsMath.Decide(Three(88.5, 40), 296, 3, 16, 8).Stacked);
    }

    [Fact]
    public void OneLineThatNoLongerFits_StacksAllThree_AtTheRegularGapWhileTheyFit()
    {
        CompactMetricsMath.Need[] needs = [new(70, 40), new(95, 60), new(70, 40)];
        var decision = CompactMetricsMath.Decide(needs, 296, 3, 16, 8);
        Assert.True(decision.Stacked);
        Assert.Equal(16, decision.Gap);
        Assert.Equal(88, decision.ColumnWidth);
    }

    [Fact]
    public void TheGapNarrowsTo8_OnlyWhen16LeavesAColumnTooNarrow()
    {
        // Stacked, one line needs 92: 88 is too narrow, 8 gives (296 - 16) / 3 = 93.3.
        CompactMetricsMath.Need[] needs = [new(150, 60), new(150, 92), new(150, 60)];
        var decision = CompactMetricsMath.Decide(needs, 296, 3, 16, 8);
        Assert.True(decision.Stacked);
        Assert.Equal(8, decision.Gap);
        Assert.Equal((296 - 16) / 3d, decision.ColumnWidth, 6);
        // Nothing to lay out: no division by zero, no negative width.
        Assert.Equal(0, CompactMetricsMath.Decide([], 296, 0, 16, 8).ColumnWidth);
        Assert.Equal(0, CompactMetricsMath.Decide(Three(70, 40), 10, 3, 16, 8).ColumnWidth);
    }

    [Theory]
    [InlineData(30, 30, 200, 50)]                     // today: the 50 slot, the values line up at x54
    [InlineData(60, 30, 200, 60)]                     // a wider label keeps its whole width once inline
    [InlineData(60, 30, 80, 46)]                      // it yields to the value, never the other way round
    [InlineData(100, 100, 50, 0)]                     // never negative
    [InlineData(30, 30, double.PositiveInfinity, 50)] // unconstrained
    public void TheInlineLabelSlot_Is50WhileItFits_AndYieldsToTheValue(double label, double value, double width, double slot) =>
        Assert.Equal(slot, SaCompactMetricLine.InlineLabelSlot(label, value, width));

    [Theory]
    [InlineData(100, 80, 12, 192, true)]
    [InlineData(100, 80, 12, 191.5, true)]  // rounding
    [InlineData(100, 80, 12, 191.4, false)]
    [InlineData(100, 0, 12, 100, true)]     // a collapsed second text takes no gap
    public void TheSummary_StaysOnOneLine_WhileBothTextsFit(double first, double second, double spacing, double width, bool fits) =>
        Assert.Equal(fits, SaSplitLinePanel.FitsOnOneLine(first, second, spacing, width));

    [Fact]
    public void TheLabelsTrimWithATooltip_AndTheValuesNeverTrim_AgainstA100PercentReserve()
    {
        var shell = AppSourceTree.LoadXaml("Controls/CompactShell.xaml");
        var lines = shell.Descendants().Where(e => e.Name.LocalName == "SaCompactMetricLine").ToList();
        Assert.Equal(3, lines.Count);
        foreach (var line in lines)
        {
            var texts = line.Elements().Where(e => e.Name.LocalName == "TextBlock").ToList();
            Assert.Equal(2, texts.Count);
            var (label, value) = (texts[0], texts[1]);
            Assert.Equal("CharacterEllipsis", Attr(label, "TextTrimming"));
            Assert.Equal("1", Attr(label, "MaxLines"));
            Assert.Equal("True", (string?)label.Attribute(PrimitivesNs + "SaTrimmedToolTip.IsEnabled"));
            Assert.Null(label.Attribute(PrimitivesNs + "SaTextScale.FixedSlot"));
            Assert.Null(Attr(value, "TextTrimming"));
            Assert.Equal("NoWrap", Attr(value, "TextWrapping"));
            Assert.Null(Attr(line, "ReserveText"));
        }

        var code = AppSourceTree.CodeWithoutComments("Controls/Primitives/SaCompactMetrics.cs");
        Assert.Contains("new PropertyMetadata(\"100%\", OnLayoutChanged)", code, StringComparison.Ordinal);
        Assert.Contains("var valueWidth = Math.Max(value?.DesiredSize.Width ?? 0, ReserveWidth(value as TextBlock));", code, StringComparison.Ordinal);
        // The "100%" reserve is in the visual tree (a third child, never seen, not hit-testable, Raw), so it gets the
        // Windows text size like the value, also when it changes while the window is open; it follows the value's
        // text-scale opt-in, and the label and value are found by skipping it.
        Assert.Contains("_reserve = new TextBlock { TextWrapping = TextWrapping.NoWrap, Opacity = 0, IsHitTestVisible = false };", code, StringComparison.Ordinal);
        Assert.Contains("AutomationProperties.SetAccessibilityView(_reserve, AccessibilityView.Raw);", code, StringComparison.Ordinal);
        Assert.Contains("Children.Add(_reserve);", code, StringComparison.Ordinal);
        Assert.Contains("_reserve.IsTextScaleFactorEnabled = value.IsTextScaleFactorEnabled;", code, StringComparison.Ordinal);
        Assert.Contains("if (ReferenceEquals(child, _reserve))", code, StringComparison.Ordinal);
        Assert.DoesNotContain("_reserve ??=", code, StringComparison.Ordinal);
        // MeasureNeed measures the texts with no width, so it invalidates the line: the line measures them again against
        // the column even when the width and the mode did not change (a trimmed label keeps its ellipsis and tooltip).
        var need = code[code.IndexOf("internal CompactMetricsMath.Need MeasureNeed()", StringComparison.Ordinal)..];
        need = need[..need.IndexOf("protected override Size MeasureOverride", StringComparison.Ordinal)];
        Assert.True(need.IndexOf("InvalidateMeasure();", StringComparison.Ordinal) > need.IndexOf("value?.Measure(infinite);", StringComparison.Ordinal));
        // The accessible names stay the row's own (the texts are Raw), whatever the layout.
        Assert.All(lines.SelectMany(l => l.Elements()), t => Assert.Equal("Raw", Attr(t, "AutomationProperties.AccessibilityView")));
    }

    [Fact]
    public void TheProbe_MeasuresTheLongNamesAndThe100PercentRow_AndReportsTheRowHeight()
    {
        var script = File.ReadAllText(Path.Combine(AppSourceTree.RepositoryRoot, "tools", "qa", "Invoke-LayoutProbe.ps1"));
        Assert.Contains("'compact-long-names' { $arguments = @('--qa-compact', '--qa-compact-scenario=long-names',", script, StringComparison.Ordinal);
        var probe = AppSourceTree.CodeWithoutComments("Qa/QaLayoutProbe.cs");
        Assert.Contains("if (root.Name == \"CompactRoot\") return CompactRows(root);", probe, StringComparison.Ordinal);
        Assert.Contains("Engine(4, \"full-01\", 100, 100, 100)", AppSourceTree.CodeWithoutComments("Qa/QaCompactCatalog.cs"), StringComparison.Ordinal);
    }
}
