using ServerMonitor.App.Qa;
using ServerMonitor.App.Tests.Architecture;
using ServerMonitor.App.Windowing;

namespace ServerMonitor.App.Tests.Qa;

/// <summary>SVA-21 PR 0. The probe's pure rules: trimmed, clipped vertically, cramped line, overlap, past the page (PR B); rounding noise is not a finding.</summary>
public sealed class QaLayoutProbeAnalysisTests
{
    private static QaLayoutText Text(
        string path = "SettingsPage/TextBlock[0]",
        double x = 0, double y = 0, double width = 100, double height = 20,
        double? required = null, double lineHeight = 0, double natural = 19, int maxLines = 0, bool trimmed = false,
        double? tight = null) =>
        new(path, x, y, width, height, required ?? height, tight ?? required ?? height, 14, natural, lineHeight, maxLines, trimmed);

    private static IReadOnlyList<QaLayoutFinding> Analyze(params QaLayoutText[] texts) =>
        QaLayoutProbeAnalysis.Analyze([new QaLayoutCapture("wide", 1280, "Wide", texts)]);

    [Fact]
    public void ACleanText_HasNoFinding()
    {
        Assert.Empty(Analyze(Text(lineHeight: 20, natural: 19)));
    }

    [Fact]
    public void ATrimmedText_IsReported()
    {
        var finding = Assert.Single(Analyze(Text(trimmed: true)));
        Assert.Equal("trimmed", finding.Kind);
        Assert.Equal("wide", finding.Width);
    }

    [Theory]
    [InlineData(21.0, false)] // within the 1-DIP rounding tolerance
    [InlineData(21.5, true)]
    [InlineData(40.0, true)]
    public void ATextThatNeedsMoreHeightThanItHas_IsClipped(double required, bool clipped)
    {
        var findings = Analyze(Text(height: 20, required: required));
        Assert.Equal(clipped, findings.Any(f => f.Kind == "clipped-vertically"));
    }

    [Fact]
    public void AMaxLinesText_IsJudgedByItsTrimming_NotAsAClip()
    {
        var findings = Analyze(Text(height: 20, required: 60, maxLines: 1, trimmed: true));
        Assert.Equal(["trimmed"], findings.Select(f => f.Kind));
    }

    [Theory]
    [InlineData(20, 19, false)]   // the 100 % token: line 20 for a natural 19
    [InlineData(20, 26.6, false)] // exactly 0.75: not under it
    [InlineData(20, 28, true)]    // ~150 %: the fixed line no longer holds the glyphs
    [InlineData(20, 37, true)]    // ~200 %
    [InlineData(0, 37, false)]    // no fixed LineHeight: the natural line always fits
    public void AFixedLineHeightUnderThreeQuartersOfTheNaturalLine_IsCramped(double lineHeight, double natural, bool cramped)
    {
        var findings = Analyze(Text(lineHeight: lineHeight, natural: natural));
        Assert.Equal(cramped, findings.Any(f => f.Kind == "cramped-line"));
    }

    [Theory]
    [InlineData(0, 25, false)]   // stacked below
    [InlineData(99.5, 0, false)] // touching within the tolerance
    [InlineData(50, 10, true)]
    [InlineData(0, 0, true)]     // the same box
    public void TwoTexts_OverlapOnlyBeyondTheTolerance_OnBothAxes(double x, double y, bool overlap)
    {
        var findings = Analyze(Text("A"), Text("B", x: x, y: y));
        Assert.Equal(overlap, findings.Any(f => f.Kind == "overlap" && f.Path == "A" && f.Detail == "B"));
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(100, 0)]
    [InlineData(double.NaN, 20)]
    [InlineData(double.PositiveInfinity, 20)]
    public void ACollapsedOrUnmeasuredText_IsNeitherAFindingNorAnOverlapPartner(double width, double height)
    {
        Assert.Empty(Analyze(Text("A", width: width, height: height, trimmed: true, lineHeight: 1, natural: 40), Text("B")));
    }

    [Theory]
    [InlineData(18.0, 19.0)]
    [InlineData(18.2, 20.0)]
    [InlineData(147.6, 149.0)]
    public void TheRequiredHeight_IsMeasuredAtTheRoundedUpWidth_PlusTheAllowance(double actual, double measured)
    {
        Assert.Equal(measured, QaLayoutProbeAnalysis.MeasureWidth(actual));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void AnUnmeasurableWidth_IsLeftAsItIs(double actual)
    {
        Assert.Equal(actual, QaLayoutProbeAnalysis.MeasureWidth(actual));
    }

    /// <summary>The first hosted run: every en-US clip at 100 % needed exactly one more line, only at the tight width.</summary>
    [Fact]
    public void ATextThatWrapsOnlyAtItsTightWidth_IsNotAFinding_ButIsCountedAsRounding()
    {
        var text = Text(height: 18, required: 18, tight: 36);

        Assert.Empty(Analyze(text));
        Assert.True(QaLayoutProbeAnalysis.WrapsOnlyAtTightWidth(text));
    }

    [Fact]
    public void ATextThatIsReallyCut_IsStillReported_AndIsNotRounding()
    {
        var text = Text(height: 18, required: 36, tight: 36);

        Assert.Equal(["clipped-vertically"], Analyze(text).Select(f => f.Kind));
        Assert.False(QaLayoutProbeAnalysis.WrapsOnlyAtTightWidth(text));
    }

    [Fact]
    public void ATextThatFitsAtBothWidths_IsNotRounding()
    {
        Assert.False(QaLayoutProbeAnalysis.WrapsOnlyAtTightWidth(Text(height: 18, required: 18, tight: 18)));
    }

    [Fact]
    public void EachCapture_IsAnalysedOnItsOwn_AndLabelledWithItsWidth()
    {
        var narrow = new QaLayoutCapture("narrow", 640, "Narrow", [Text("A", trimmed: true)]);
        var wide = new QaLayoutCapture("wide", 1280, "Wide", [Text("A")]);

        var finding = Assert.Single(QaLayoutProbeAnalysis.Analyze([narrow, wide]));

        Assert.Equal("narrow", finding.Width);
    }

    // SVA-21 PR A: a theme item is a fixed-size parent; its one-line label at a large text scale can need more.
    private static QaLayoutText InItem(double required, double clipX = 0, double clipWidth = 88) =>
        Text("SettingsPage/RadioButton#ThemeSystemItem/StackPanel[0]/TextBlock#ThemeSystemLabel", x: 31, y: 7, width: 50, height: 14) with
        {
            RequiredWidth = required, ClipX = clipX, ClipY = 0, ClipWidth = clipWidth, ClipHeight = 28,
            ClipPath = "SettingsPage/RadioButton#ThemeSystemItem",
        };

    [Fact]
    public void ALabelThatSticksOutOfItsFixedSizeItem_IsClippedByParent()
    {
        var finding = Assert.Single(Analyze(InItem(required: 69)));

        Assert.Equal("clipped-by-parent", finding.Kind);
        Assert.Equal("SettingsPage/RadioButton#ThemeSystemItem/StackPanel[0]/TextBlock#ThemeSystemLabel", finding.Path);
        Assert.Equal("right +12 of SettingsPage/RadioButton#ThemeSystemItem", finding.Detail);
    }

    [Theory]
    [InlineData(57, false)] // ends at 88: fits
    [InlineData(58, false)] // 1 DIP over: rounding, within the tolerance
    [InlineData(58.5, true)]
    public void ALabelInsideItsItem_IsNotAFinding_UpToTheTolerance(double required, bool clipped)
    {
        Assert.Equal(clipped, Analyze(InItem(required)).Any(f => f.Kind == "clipped-by-parent"));
    }

    [Fact]
    public void TheLabelsOwnWidth_CountsWhenItIsWiderThanWhatItNeeds()
    {
        Assert.Equal("right +12", QaLayoutProbeAnalysis.OutsideParent(InItem(required: double.NaN) with { Width = 69 }));
    }

    [Fact]
    public void EverySideIsReported()
    {
        var text = Text(x: -3, y: -4, width: 110, height: 30) with { ClipX = 0, ClipY = 0, ClipWidth = 100, ClipHeight = 20 };

        Assert.Equal("left +3, top +4, right +7, bottom +6", QaLayoutProbeAnalysis.OutsideParent(text));
    }

    [Fact]
    public void ATextWithNoClippingAncestor_IsNeverClippedByParent()
    {
        var free = Text(width: 500) with { RequiredWidth = 900 };

        Assert.Null(QaLayoutProbeAnalysis.OutsideParent(free));
        Assert.Empty(Analyze(free));
        Assert.Null(QaLayoutProbeAnalysis.OutsideParent(InItem(required: 200) with { ClipWidth = double.NaN }));
    }

    // SVA-21 PR B: the page's visible area in the narrow window, after a 24-DIP page inset on each side.
    private static IReadOnlyList<QaLayoutFinding> InPage(params QaLayoutText[] texts) =>
        QaLayoutProbeAnalysis.Analyze([new QaLayoutCapture("narrow", 640, "Narrow", texts, VisibleLeft: 0, VisibleWidth: 592)]);

    [Fact]
    public void ARowWiderThanThePage_IsPastThePage_EvenWhenEachLabelFitsItsItem()
    {
        // The third theme item of a row that no longer fits: its label sits inside its own item (no parent finding).
        var label = InItem(required: 50) with { X = 560, ClipX = 549, Path = "SettingsPage/RadioButton#ThemeDarkItem/TextBlock#ThemeDarkLabel" };

        var finding = Assert.Single(InPage(label));

        Assert.Equal("past-page", finding.Kind);
        Assert.Equal("narrow", finding.Width);
        Assert.Equal("right +18 of the visible width 592", finding.Detail);
        Assert.Null(QaLayoutProbeAnalysis.OutsideParent(label));
    }

    [Theory]
    [InlineData(492, 100, false)]  // ends exactly at the edge
    [InlineData(493, 100, false)]  // 1 DIP over: rounding, within the tolerance
    [InlineData(493.5, 100, true)]
    [InlineData(0, 592, false)]
    [InlineData(-1, 50, false)]
    [InlineData(-1.5, 50, true)]   // starts before the visible area
    public void ATextIsPastThePage_OnlyBeyondTheTolerance(double x, double width, bool past)
    {
        Assert.Equal(past, InPage(Text(x: x, width: width)).Any(f => f.Kind == "past-page"));
    }

    [Fact]
    public void ANoWrapText_IsJudgedByTheWidthItNeeds_AndBothSidesAreReported()
    {
        Assert.Equal("right +8", QaLayoutProbeAnalysis.PastPage(Text(x: 500, width: 90) with { RequiredWidth = 100 }, 0, 592));
        Assert.Equal("left +2, right +10", QaLayoutProbeAnalysis.PastPage(Text(x: -2, width: 604), 0, 592));
        Assert.Equal("left +4", QaLayoutProbeAnalysis.PastPage(Text(x: 20, width: 10), 24, 568));
    }

    /// <summary>SVA-84: a hint that ends in "…" inside its field was also reported as cut by the field.</summary>
    [Fact]
    public void ATrimmedText_IsJudgedByItsBox_NotByTheWidthItWouldNeed()
    {
        var inItem = InItem(required: 200) with { IsTextTrimmed = true };
        Assert.Equal(["trimmed"], Analyze(inItem).Select(f => f.Kind));

        var inPage = Text(x: 100, width: 298) with { IsTextTrimmed = true, RequiredWidth = 600 };
        Assert.Equal(["trimmed"], InPage(inPage).Select(f => f.Kind));
        // The same texts without the ellipsis are really cut.
        Assert.Equal(["clipped-by-parent"], Analyze(inItem with { IsTextTrimmed = false }).Select(f => f.Kind));
        Assert.Equal(["past-page"], InPage(inPage with { IsTextTrimmed = false }).Select(f => f.Kind));
    }

    [Fact]
    public void ATrimmedText_WhoseBoxSticksOut_IsStillAFinding()
    {
        Assert.Equal("right +12", QaLayoutProbeAnalysis.OutsideParent(InItem(required: 200) with { IsTextTrimmed = true, Width = 69 }));
        Assert.Equal("right +8", QaLayoutProbeAnalysis.PastPage(Text(x: 500, width: 100) with { IsTextTrimmed = true, RequiredWidth = 300 }, 0, 592));
    }

    [Fact]
    public void AnUnknownPageEdge_IsNeverAFinding()
    {
        var wide = Text(x: 0, width: 5000);

        Assert.Null(QaLayoutProbeAnalysis.PastPage(wide, double.NaN, 592));
        Assert.Null(QaLayoutProbeAnalysis.PastPage(wide, 0, double.NaN));
        Assert.Null(QaLayoutProbeAnalysis.PastPage(wide, 0, 0));
        Assert.Empty(Analyze(wide)); // a capture without the page edge (the default)
    }

    // SVA-73: a page 600 x 400 with a scroller at y 100 that moves its content down.
    private static readonly QaLayoutArea Page = new(0, 0, 600, 400, ScrollsAcross: false, ScrollsDown: false, ScrollerPath: null);
    private static readonly QaLayoutArea Scroller = new(0, 100, 600, 300, ScrollsAcross: false, ScrollsDown: true, ScrollerPath: "P/ScrollViewer#S");

    private static string[] KindsIn(QaLayoutArea area, QaLayoutText text) => [.. Analyze(text with { Area = area }).Select(f => f.Kind)];

    [Theory]
    [InlineData(380, false)]
    [InlineData(381, false)] // within the tolerance
    [InlineData(390, true)]
    [InlineData(-10, true)]
    public void ATextOutsideTheVisibleHeight_IsPastTheBottom_WhenNothingScrollsToIt(double y, bool past)
    {
        Assert.Equal(past ? ["past-bottom"] : [], KindsIn(Page, Text(y: y)));
        Assert.Empty(KindsIn(Scroller, Text(y: y)));
    }

    [Fact]
    public void AScrollerSqueezedUnderOneLine_HidesItsText()
    {
        Assert.Empty(KindsIn(Scroller with { Height = 19 }, Text(y: 900)));
        Assert.Equal(["past-bottom"], KindsIn(Scroller with { Height = 8 }, Text(y: 900)));
        Assert.Equal("scroller shows 0, one line needs 19", QaLayoutProbeAnalysis.PastBottom(Text() with { Area = Scroller with { Height = -30 } }));
    }

    [Fact]
    public void ATextPastTheSide_IsJudgedByItsOwnArea_UnlessAScrollerMovesItAcross()
    {
        var text = Text(x: 580, y: 120, width: 100);

        Assert.Equal(["past-page"], KindsIn(Scroller, text));
        Assert.Empty(KindsIn(Scroller with { ScrollsAcross = true }, text));
    }

    [Fact]
    public void TextsInDifferentScrollers_OverlapOnlyWhereBothShow()
    {
        var header = Text("header", y: 60, height: 30) with { Area = Page };
        var scrolledUnder = Text("row", y: 70) with { Area = Scroller };
        var shown = Text("tall", y: 90, height: 30) with { Area = Page };

        Assert.Empty(Analyze(header, scrolledUnder));
        Assert.Single(Analyze(shown, Text("row", y: 105) with { Area = Scroller }), f => f.Kind == "overlap");
        // In the same scroller two boxes are compared whole, on screen or not.
        Assert.Single(Analyze(Text("a", y: 900) with { Area = Scroller }, Text("b", y: 905) with { Area = Scroller }), f => f.Kind == "overlap");
    }

    // SVA-73, History.data at 100 %: the "0" of a chart's Y axis is centred on the base line, so it sits half a line under
    // the axis Canvas, which draws it whole.
    private static readonly QaLayoutAncestor AxisCanvas = new(IsScroller: false, IsCanvas: true, HasClip: false, HasFixedSize: true);
    private static readonly QaLayoutAncestor FixedItem = new(IsScroller: false, IsCanvas: false, HasClip: false, HasFixedSize: true);
    private static readonly QaLayoutAncestor Free = new(IsScroller: false, IsCanvas: false, HasClip: false, HasFixedSize: false);
    private static readonly QaLayoutAncestor ScrollerAncestor = new(IsScroller: true, IsCanvas: false, HasClip: false, HasFixedSize: false);

    [Fact]
    public void ACanvasWithNoClip_DoesNotCutItsLabels()
    {
        Assert.Equal(-1, QaLayoutProbeAnalysis.CuttingAncestor([AxisCanvas, Free]));
    }

    [Fact]
    public void ALabelInACanvas_IsStillJudgedByTheNextAncestorThatCuts_OrByTheCanvasClip()
    {
        // The same label cut by the fixed card around the chart, or by a Canvas that does clip, is still a finding.
        Assert.Equal(2, QaLayoutProbeAnalysis.CuttingAncestor([AxisCanvas, Free, FixedItem]));
        Assert.Equal(0, QaLayoutProbeAnalysis.CuttingAncestor([AxisCanvas with { HasClip = true }, FixedItem]));
        Assert.Equal(1, QaLayoutProbeAnalysis.CuttingAncestor([Free, FixedItem with { HasClip = true, HasFixedSize = false }]));
    }

    [Fact]
    public void AnythingElse_IsCutAsBefore()
    {
        Assert.Equal(0, QaLayoutProbeAnalysis.CuttingAncestor([FixedItem, AxisCanvas]));
        Assert.Equal(-1, QaLayoutProbeAnalysis.CuttingAncestor([Free, ScrollerAncestor, FixedItem])); // a scroller ends it
        Assert.Equal(-1, QaLayoutProbeAnalysis.CuttingAncestor([AxisCanvas, ScrollerAncestor, FixedItem]));
        Assert.Equal(-1, QaLayoutProbeAnalysis.CuttingAncestor([]));
    }

    // SVA-73, Workloads.problems narrow at 100 %: the services list has its own scrolling off there, so it grows and moves with
    // the page, which scrolls; the list starts under the page's fold.
    private static readonly QaLayoutScroller PageScroll = new(Top: 60, ViewportHeight: 840, ScrollsDown: true);
    private static readonly QaLayoutScroller ListBelowTheFold = new(Top: 1100, ViewportHeight: 600, ScrollsDown: false);

    [Fact]
    public void AListWithItsScrollingOff_BelowTheFoldOfAPageThatScrolls_IsNotHidden()
    {
        // The page's viewport (840), at most the list's own height (600): where the list sits does not count.
        var shows = QaLayoutProbeAnalysis.ScrollerShows([ListBelowTheFold, PageScroll], pageHeight: 900);
        Assert.Equal(600, shows);

        // What the probe saw before: the area cut by both viewports is empty.
        var area = Scroller with { Y = 1100, Height = -200, ScrollerShows = shows };
        Assert.Empty(KindsIn(area, Text(y: 1100)));
        Assert.Equal(["past-bottom"], KindsIn(area with { ScrollerShows = double.NaN }, Text(y: 1100)));
    }

    [Fact]
    public void AScrollerReallySqueezed_StillHidesItsText()
    {
        // The list scrolls by itself and the rows around it left it 8 DIPs.
        var squeezed = QaLayoutProbeAnalysis.ScrollerShows([new(Top: 400, ViewportHeight: 8, ScrollsDown: true), PageScroll], 900);
        Assert.Equal(8, squeezed);
        Assert.Equal(["past-bottom"], KindsIn(Scroller with { ScrollerShows = squeezed }, Text(y: 400)));

        // A list with its scrolling off, squeezed to 8 inside the page: its height still counts, only its place does not.
        var squeezedOff = QaLayoutProbeAnalysis.ScrollerShows([ListBelowTheFold with { ViewportHeight = 8 }, PageScroll], 900);
        Assert.Equal(8, squeezedOff);
        Assert.Equal(["past-bottom"], KindsIn(Scroller with { ScrollerShows = squeezedOff }, Text(y: 1100)));

        // A scrolling list pushed past the bottom of a page that does not scroll shows nothing.
        var pushedOut = QaLayoutProbeAnalysis.ScrollerShows([new(Top: 890, ViewportHeight: 300, ScrollsDown: true)], 900);
        Assert.Equal(10, pushedOut);
        Assert.Equal(["past-bottom"], KindsIn(Scroller with { ScrollerShows = pushedOut }, Text(y: 900)));
    }

    [Fact]
    public void AnOuterScrollerThatDoesNotScroll_StillCutsTheViewport()
    {
        var cut = QaLayoutProbeAnalysis.ScrollerShows(
            [new(Top: 100, ViewportHeight: 300, ScrollsDown: true), new(Top: 0, ViewportHeight: 110, ScrollsDown: false)], 900);
        Assert.Equal(10, cut);
        Assert.True(double.IsNaN(QaLayoutProbeAnalysis.ScrollerShows([ListBelowTheFold], 900)));
        Assert.True(double.IsNaN(QaLayoutProbeAnalysis.ScrollerShows([], 900)));
    }

    // SVA-73, Editor.import at 100 %: the import dialog is drawn over the editor form, which is inert behind it.
    [Fact]
    public void ATextBehindAModalLayer_DoesNotOverlapTheLayer()
    {
        var formLabel = Text("ServerEditorPage/SaInertHost#PageHost/TextBlock#AuthTitle", y: 100) with { BehindModal = true };
        var dialogTitle = Text("ServerEditorPage/Border#DialogLayer/TextBlock[0]", y: 105);

        Assert.Empty(Analyze(formLabel, dialogTitle));
    }

    [Fact]
    public void TextsOnTheSameSideOfAModalLayer_StillOverlap()
    {
        var dialogTitle = Text("ServerEditorPage/Border#DialogLayer/TextBlock[0]", y: 105);
        var dialogBody = Text("ServerEditorPage/Border#DialogLayer/TextBlock[1]", y: 110);
        var formLabel = Text("ServerEditorPage/SaInertHost#PageHost/TextBlock#AuthTitle", y: 100) with { BehindModal = true };
        var formHelper = Text("ServerEditorPage/SaInertHost#PageHost/TextBlock#AuthHelper", y: 108) with { BehindModal = true };

        Assert.Single(Analyze(dialogTitle, dialogBody), f => f.Kind == "overlap");
        Assert.Single(Analyze(formLabel, formHelper), f => f.Kind == "overlap");
        // Behind the layer a text is still judged on its own.
        Assert.Equal(["trimmed"], Analyze(formLabel with { IsTextTrimmed = true }).Select(f => f.Kind));
    }

    [Fact]
    public void AFinding_NamesItsScreen()
    {
        var finding = Assert.Single(QaLayoutProbeAnalysis.Analyze([new QaLayoutCapture("wide", 1280, null, [Text(trimmed: true)], Screen: "Servers")]));
        Assert.Equal("Servers", finding.Screen);
    }

    [Fact]
    public void TheReportSchema_NamesTheNewKind()
    {
        Assert.Equal("serveralyzer.qa.layout-probe/5", QaLayoutProbeReport.SchemaId);
    }

    /// <summary>SVA-83: the skipped widths and the widths per screen are written and read back with the report.</summary>
    [Fact]
    public void AReport_KeepsItsSkippedWidths()
    {
        var report = new QaLayoutProbeReport(QaLayoutProbeReport.SchemaId, "now", "en-US", 1, [Minimum("Narrow")], [], null,
            WidthsPerScreen: 3, Skipped: [new QaLayoutSkip("Overview", "narrow", 640, "Narrow", "minimum")]);

        var json = System.Text.Json.JsonSerializer.Serialize(report, QaLayoutProbeReport.JsonOptions);
        var back = System.Text.Json.JsonSerializer.Deserialize<QaLayoutProbeReport>(json, QaLayoutProbeReport.JsonOptions)!;

        Assert.Equal(3, back.WidthsPerScreen);
        Assert.Equal(new QaLayoutSkip("Overview", "narrow", 640, "Narrow", "minimum"), Assert.Single(back.Skipped!));
    }

    private static QaLayoutCapture Minimum(string? state, double client = 544) =>
        new("minimum", 544, state, [Text()], Screen: "Overview", ClientWidthDips: client, ClientHeightDips: 900);

    /// <summary>SVA-83: Narrow that reaches the minimum's state, read twice the same, is not measured again.</summary>
    [Fact]
    public void Narrow_WithTheMinimumsState_IsSkipped()
    {
        Assert.True(QaLayoutProbeAnalysis.SkipsNarrow(Minimum("Narrow"), "narrow", 640, 640, "Narrow", "Narrow"));
        Assert.True(QaLayoutProbeAnalysis.SkipsNarrow(Minimum("StackedCompact"), "narrow", 640, 640.4, "StackedCompact", "StackedCompact"));
    }

    /// <summary>
    /// SVA-83: everything else is measured: another state, a state still changing, a screen with no state (the sidebar),
    /// a width not reached (at the minimum or at Narrow), no minimum capture, and any width but Narrow.
    /// </summary>
    [Theory]
    [InlineData("Narrow", "narrow", 640.0, "Medium", "Medium")]
    [InlineData("Narrow", "narrow", 640.0, "Narrow", "Medium")]
    [InlineData("Narrow", "narrow", 640.0, null, null)]
    [InlineData(null, "narrow", 640.0, null, null)]
    [InlineData("Narrow", "narrow", 600.0, "Narrow", "Narrow")]
    [InlineData("Narrow", "wide", 640.0, "Narrow", "Narrow")]
    [InlineData("Narrow", "minimum", 640.0, "Narrow", "Narrow")]
    [InlineData("narrow", "narrow", 640.0, "Narrow", "Narrow")]
    public void Narrow_WithAnotherOrUnknownState_IsMeasured(string? minimumState, string width, double client, string? state, string? again) =>
        Assert.False(QaLayoutProbeAnalysis.SkipsNarrow(Minimum(minimumState), width, 640, client, state, again));

    [Fact]
    public void Narrow_IsMeasured_WhenTheMinimumWasNotReachedOrNotMeasured()
    {
        Assert.False(QaLayoutProbeAnalysis.SkipsNarrow(Minimum("Narrow", client: 560), "narrow", 640, 640, "Narrow", "Narrow"));
        Assert.False(QaLayoutProbeAnalysis.SkipsNarrow(null, "narrow", 640, 640, "Narrow", "Narrow"));
        Assert.False(QaLayoutProbeAnalysis.SkipsNarrow(Minimum("Narrow") with { Width = "narrow" }, "narrow", 640, 640, "Narrow", "Narrow"));
    }

    /// <summary>
    /// SVA-83: the probe checks Narrow before its full capture, records what it skipped in the report, and a skipped width
    /// is never added to the captures.
    /// </summary>
    [Fact]
    public void TheProbe_ChecksNarrow_BeforeCapturingIt_AndReportsTheSkip()
    {
        var code = AppSourceTree.CodeWithoutComments("Qa/QaLayoutProbe.cs");
        var check = code.IndexOf("await SameStateAsync(", StringComparison.Ordinal);
        var capture = code.IndexOf("await CaptureAsync(window, screen, name, dips, height)", StringComparison.Ordinal);
        Assert.True(check > 0 && capture > check, "the Narrow check must come before the full capture");
        Assert.Contains("skipped.Add(skip);\n                            continue;", code.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("QaLayoutProbeAnalysis.SkipsNarrow(", code, StringComparison.Ordinal);
        Assert.Contains("widthsPerScreen, skipped)", code, StringComparison.Ordinal);
    }

    /// <summary>
    /// SVA-83: the stage file holds the probe's own names, the width, the step and when it began, and nothing else: a name
    /// with anything but letters, digits, '.', '-' or '_' is cleaned, so no text, server name or path is written.
    /// </summary>
    [Fact]
    public void TheStage_HoldsOnlyTheProbesNames_WidthStepAndTime()
    {
        var stage = QaLayoutProbeStage.Create("ServerDetail.healthy", "minimum", 544, "settle", new DateTime(2026, 1, 1, 0, 0, 5, DateTimeKind.Utc));
        var json = System.Text.Json.JsonSerializer.Serialize(stage, QaLayoutProbeReport.JsonOptions);
        using var document = System.Text.Json.JsonDocument.Parse(json);

        Assert.Equal(
            ["Schema", "Screen", "Width", "WidthDips", "Step", "StartedAtUtc"],
            document.RootElement.EnumerateObject().Select(property => property.Name));
        Assert.Equal(QaLayoutProbeStage.SchemaId, stage.Schema);
        Assert.Equal("2026-01-01T00:00:05.0000000Z", stage.StartedAtUtc);
        Assert.Equal("ServerDetail.healthy minimum settle", stage.Label);
        Assert.Equal("report", QaLayoutProbeStage.Create(null, null, -3, "report", DateTime.UtcNow).Label);
        Assert.Equal(0, QaLayoutProbeStage.Create(null, null, -3, "report", DateTime.UtcNow).WidthDips);
    }

    [Theory]
    [InlineData("Overview", "Overview")]
    [InlineData("Compact.long-names", "Compact.long-names")]
    [InlineData(@"C:\Users\ana\casa 01", "C__Users_ana_casa_01")]
    [InlineData("Visão geral", "Vis_o_geral")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void AStageName_KeepsOnlySafeCharacters(string? name, string safe) =>
        Assert.Equal(safe, QaLayoutProbeStage.SafeName(name));

    [Fact]
    public void AStageName_IsCut_AndAnUnknownStepIsRefused()
    {
        Assert.Equal(QaLayoutProbeStage.MaxNameLength, QaLayoutProbeStage.SafeName(new string('a', 200)).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => QaLayoutProbeStage.Create("Overview", "wide", 1280, "casa-01", DateTime.UtcNow));
    }

    /// <summary>
    /// SVA-83: the stage file is written next to the report (the launch's QA folder, never through a reparse point) at
    /// every step of a capture and at the exit, so a killed launch says where it was.
    /// </summary>
    [Fact]
    public void TheProbe_WritesItsStage_AtEveryStep_InTheQaFolder()
    {
        var code = AppSourceTree.CodeWithoutComments("Qa/QaLayoutProbe.cs");
        foreach (var step in QaLayoutProbeStage.Steps)
        {
            Assert.Contains($"\"{step}\");", code, StringComparison.Ordinal);
        }

        Assert.Contains("Path.Combine(s_stageDirectory, QaLayoutProbeStage.FileName)", code, StringComparison.Ordinal);
        var open = code[code.IndexOf("private static void OpenStageFile()", StringComparison.Ordinal)..];
        Assert.Contains("QaStartupIsolation.DefaultRoot()", open[..open.IndexOf("s_stageDirectory = directory;", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.Contains("QaPathSafety.CrossesReparsePoint(directory)) return;", open, StringComparison.Ordinal);
        Assert.True(
            code.IndexOf("\"exit\");", StringComparison.Ordinal) < code.IndexOf("Environment.Exit(exitCode);", StringComparison.Ordinal),
            "the exit stage must be written before the process exits");
    }

    /// <summary>The first hosted run of the parent check: a NaN field made the serializer throw, so no report at all.</summary>
    [Fact]
    public void AReportWithUnmeasuredFields_IsStillWritten_AndReadBack()
    {
        var text = Text() with { RequiredWidth = double.NaN };
        var report = new QaLayoutProbeReport(QaLayoutProbeReport.SchemaId, "now", "en-US", 2, [new QaLayoutCapture("wide", 1280, "Wide", [text])], [], null);

        var json = System.Text.Json.JsonSerializer.Serialize(report, QaLayoutProbeReport.JsonOptions);
        var back = System.Text.Json.JsonSerializer.Deserialize<QaLayoutProbeReport>(json, QaLayoutProbeReport.JsonOptions)!;

        var read = Assert.Single(Assert.Single(back.Captures).Texts);
        Assert.True(double.IsNaN(read.RequiredWidth));
        Assert.True(double.IsNaN(read.ClipX));
        Assert.Null(read.ClipPath);
        Assert.True(double.IsNaN(Assert.Single(back.Captures).VisibleLeft));
    }
    /// <summary>SVA-73: the width decides the layout state, so it must match within 1 DIP, wider or narrower.</summary>
    [Theory]
    [InlineData(1280, 1280, true)]
    [InlineData(1280, 1280.6, true)]
    [InlineData(1280, 1279.2, true)]
    [InlineData(1280, 1008, false)]
    [InlineData(640, 642, false)]
    [InlineData(1280, double.NaN, false)]
    public void TheWidth_IsReachedOnlyWithinTheTolerance(double requested, double actual, bool reached) =>
        Assert.Equal(reached, QaLayoutProbeAnalysis.WidthReached(requested, actual));

    /// <summary>
    /// SVA-83: Standard is measured from the smallest window the app allows, read from its own size rules, then Narrow
    /// and Wide. The minimum is the outer window, so the content there is that width minus the window's frame.
    /// </summary>
    [Fact]
    public void TheStandardWidths_StartAtTheAppMinimumWindow()
    {
        Assert.Equal(
            new (string, int)[] { ("minimum", WindowSizeConstraints.Standard.MinWidth), ("narrow", 640), ("wide", 1280) },
            QaLayoutProbeAnalysis.StandardWidths(frameWidthPixels: 0, rasterizationScale: 1.0));
        Assert.Equal(("minimum", WindowSizeConstraints.Standard.MinWidth - 16), QaLayoutProbeAnalysis.StandardWidths(16, 1.0)[0]);
    }

    /// <summary>
    /// SVA-83: at any display scale the window the probe asks for is the minimum itself, never under it (the app's clamp
    /// would widen it, and the width asked for would not be reached) and never a whole DIP over it.
    /// </summary>
    [Theory]
    [InlineData(0, 1.0)]
    [InlineData(16, 1.0)]
    [InlineData(20, 1.25)]
    [InlineData(24, 1.5)]
    [InlineData(27, 1.75)]
    [InlineData(32, 2.0)]
    [InlineData(36, 2.25)]
    public void TheMinimumWidth_AsksForTheMinimumWindow_AtEveryScale(int frame, double scale)
    {
        var minimum = QaLayoutProbeAnalysis.StandardWidths(frame, scale)[0].Dips;
        int OuterPixels(int dips) => (int)Math.Round(dips * scale) + frame;

        Assert.True(OuterPixels(minimum) >= WindowSizeConstraints.Standard.MinWidth);
        Assert.True(OuterPixels(minimum - 1) < WindowSizeConstraints.Standard.MinWidth);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void AnInvalidScale_CountsAsOne(double scale) =>
        Assert.Equal(WindowSizeConstraints.Standard.MinWidth - 16, QaLayoutProbeAnalysis.StandardWidths(16, scale)[0].Dips);

    /// <summary>SVA-83: the probe takes its Standard widths from there, with no second copy of the numbers.</summary>
    [Fact]
    public void TheProbe_TakesItsStandardWidthsFromTheAnalysis()
    {
        var code = AppSourceTree.CodeWithoutComments("Qa/QaLayoutProbe.cs");
        Assert.Contains("QaLayoutProbeAnalysis.StandardWidths(", code, StringComparison.Ordinal);
        foreach (var number in new[] { "560", "640", "1280" })
        {
            Assert.DoesNotMatch(@"(?<![\w.])" + number + @"(?![\w.])", code);
        }
    }

    /// <summary>
    /// SVA-73: run 51360420163 had 640x930 for 640x900 (the caption band, content in the title bar). Taller passes and is
    /// recorded; shorter (a window cut down by the display, 779 in run 51357245336) is an error.
    /// </summary>
    [Theory]
    [InlineData(900, 900, true)]
    [InlineData(900, 930, true)]
    [InlineData(704, 734, true)]
    [InlineData(900, 899.2, true)]
    [InlineData(900, 898.5, false)]
    [InlineData(900, 779, false)]
    [InlineData(900, 721, false)]
    [InlineData(900, double.NaN, false)]
    [InlineData(900, double.PositiveInfinity, false)]
    public void TheHeight_IsReachedWhenAtLeastTheRequest(double requested, double actual, bool reached) =>
        Assert.Equal(reached, QaLayoutProbeAnalysis.HeightReached(requested, actual));

    /// <summary>SVA-73: the sidebar is a rail, so empty, only below the breakpoint of the width really measured.</summary>
    [Theory]
    [InlineData(true, 640, true)]
    [InlineData(true, 1039, true)]
    [InlineData(true, 1040, false)]
    [InlineData(true, 1280, false)]
    [InlineData(true, double.NaN, false)]
    [InlineData(false, 640, false)]
    public void NoText_IsAcceptedOnlyForTheRail_BelowTheBreakpoint(bool rail, double width, bool accepted) =>
        Assert.Equal(accepted, QaLayoutProbeAnalysis.AcceptsNoText(rail, width, 1040));

    [Fact]
    public void ACrash_KeepsTypeHResultAndFrames_NeverTheMessage()
    {
        Exception thrown;
        try
        {
            try
            {
                throw new InvalidOperationException("Servidor casa-01 at 10.0.0.5");
            }
            catch (Exception inner)
            {
                throw new System.Runtime.InteropServices.COMException("Painel Visão geral", inner);
            }
        }
        catch (Exception outer)
        {
            thrown = outer;
        }

        var crash = QaLayoutProbeCrash.From(thrown, "xaml", "FirstRun.2 Wide", "2026-01-01T00:00:00Z");
        var json = System.Text.Json.JsonSerializer.Serialize(crash, QaLayoutProbeReport.JsonOptions);

        Assert.Equal(QaLayoutProbeCrash.SchemaId, crash.Schema);
        Assert.Equal(2, crash.Exceptions.Count);
        Assert.Equal("System.Runtime.InteropServices.COMException", crash.Exceptions[0].Type);
        Assert.Equal("0x80004005", crash.Exceptions[0].HResult);
        Assert.Equal("System.InvalidOperationException", crash.Exceptions[1].Type);
        Assert.Equal("0x80131509", crash.Exceptions[1].HResult);
        Assert.NotEmpty(crash.Exceptions[0].Frames);
        Assert.All(crash.Exceptions.SelectMany(e => e.Frames), frame => Assert.StartsWith("at ", frame, StringComparison.Ordinal));
        Assert.DoesNotContain("casa-01", json, StringComparison.Ordinal);
        Assert.DoesNotContain("10.0.0.5", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Painel", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ACrashWithNoException_StillNamesItsSourceAndStage()
    {
        var crash = QaLayoutProbeCrash.From(null, "appdomain", null, "2026-01-01T00:00:00Z");
        Assert.Empty(crash.Exceptions);
        Assert.Equal("appdomain", crash.Source);
        Assert.Equal("0xC000027B", QaLayoutProbeCrashException.Hex(unchecked((int)0xC000027B)));
    }
}
