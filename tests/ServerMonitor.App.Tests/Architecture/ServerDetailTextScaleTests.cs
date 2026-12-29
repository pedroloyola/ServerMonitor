using System.Xml.Linq;

namespace ServerMonitor.App.Tests.Architecture;

/// <summary>
/// SVA-73. Server detail at a larger Windows text size: the breadcrumb, the identity row, the info strips, the Ligação
/// key/value rows and the Explorar rows grow or wrap instead of cutting their text. With the QA data each is one line at
/// 100 %, where the layout is the Figma one; these pin that no slot there goes back to a fixed height or a cut. The slots
/// that carry user or module data (the address in the subtitle, the inline values, a module's row detail) stop at 2
/// lines with an ellipsis, so a long address grows a row by one line at most, at any text size.
/// </summary>
public sealed class ServerDetailTextScaleTests
{
    private static readonly XDocument Page = AppSourceTree.LoadXaml("Views/ServerDetailPage.xaml");
    private static readonly XDocument Primitives = AppSourceTree.LoadXaml("Styles/Components/Sa.Primitives.xaml");

    // The one control template of a primitive (SaListRow's is on its keyed base style).
    private static XElement Template(string control) => Primitives.Descendants()
        .Single(e => e.Name.LocalName == "ControlTemplate" && (string?)e.Attribute("TargetType") == $"primitives:{control}");

    private static XElement Named(XContainer root, string name) =>
        root.Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Name") == name);

    [Fact]
    public void TheBreadcrumb_HasAMinimumHeight_NotAFixedOne()
    {
        // A Grid, not a horizontal StackPanel: the current page's name gets the width that is left and wraps in it.
        var template = Template("SaBreadcrumb");
        Assert.DoesNotContain(template.Descendants(), e => e.Name.LocalName == "StackPanel");
        var row = template.Descendants().Single(e => e.Name.LocalName == "Grid");
        Assert.Equal("22", (string?)row.Attribute("MinHeight"));
        Assert.Null(row.Attribute("Height"));
        Assert.Equal(["Auto", "Auto", "*"], row.Descendants().Where(e => e.Name.LocalName == "ColumnDefinition").Select(c => (string?)c.Attribute("Width")));
        var current = row.Elements().Single(e => e.Name.LocalName == "TextBlock");
        Assert.Equal("2", (string?)current.Attribute("Grid.Column"));
        Assert.Equal("Wrap", (string?)current.Attribute("TextWrapping"));
    }

    [Fact]
    public void TheInlineKeyValueRow_WrapsItsKeyInTheColumn_AndItsValueInTheRest()
    {
        var template = Template("SaKeyValueRow");
        var inline = template.Descendants().Single(e => e.Name.LocalName == "VisualState" && (string?)e.Attribute(AppSourceTree.Xaml + "Name") == "Inline");
        var setters = inline.Descendants().Where(e => e.Name.LocalName == "Setter")
            .ToDictionary(e => (string)e.Attribute("Target")!, e => (string?)e.Attribute("Value"), StringComparer.Ordinal);
        Assert.Equal("190", setters["KeyColumn.Width"]); // the Figma key column, unchanged
        Assert.Equal("*", setters["ValueColumn.Width"]);
        Assert.Equal("Wrap", setters["PART_Key.TextWrapping"]);
        Assert.Equal("Wrap", setters["PART_Value.TextWrapping"]);
        Assert.Equal("2", setters["PART_Value.MaxLines"]); // an address or a user name: one more line at most
        Assert.Equal("CharacterEllipsis", setters["PART_Value.TextTrimming"]);
        Assert.False(setters.ContainsKey("PART_Key.MaxLines")); // the key is our own short label
        // Stacked keeps its layout: the value sits under the key, and the second column stays Auto (empty).
        Assert.Equal("Auto", (string?)Named(template, "ValueColumn").Attribute("Width"));
    }

    [Fact]
    public void TheRichListRowDetail_Wraps_AndStopsAtTwoLines()
    {
        var detail = Named(Template("SaListRow"), "PART_Detail");
        Assert.Equal("Wrap", (string?)detail.Attribute("TextWrapping"));
        Assert.Equal("2", (string?)detail.Attribute("MaxLines")); // a feature module can give any detail
        Assert.Equal("CharacterEllipsis", (string?)detail.Attribute("TextTrimming"));
    }

    /// <summary>SVA-84: only a rich row's title wraps; a simple row (a server on the overview) keeps its one line.</summary>
    [Fact]
    public void TheListRowTitle_WrapsToTwoLines_OnlyInTheRichState()
    {
        var template = Template("SaListRow");
        var title = Named(template, "PART_Title");
        Assert.Equal("{TemplateBinding Title}", (string?)title.Attribute("Text"));
        Assert.Equal("CharacterEllipsis", (string?)title.Attribute("TextTrimming"));
        Assert.Null(title.Attribute("TextWrapping"));
        Assert.Null(title.Attribute("MaxLines"));
        var setters = template.Descendants().Where(e => e.Name.LocalName == "Setter" && ((string?)e.Attribute("Target"))?.StartsWith("PART_Title.", StringComparison.Ordinal) == true).ToList();
        Assert.All(setters, s => Assert.Equal("Rich", (string?)s.Ancestors().First(e => e.Name.LocalName == "VisualState").Attribute(AppSourceTree.Xaml + "Name")));
        Assert.Equal([("PART_Title.TextWrapping", "Wrap"), ("PART_Title.MaxLines", "2")],
            setters.Select(s => ((string)s.Attribute("Target")!, (string)s.Attribute("Value")!)));
    }

    /// <summary>SVA-84: the status line and the actions wrap instead of running past a narrow page.</summary>
    [Theory]
    [InlineData("IdentityStatus", "{StaticResource SaSpace12}", 3)]
    [InlineData("IdentityActions", "{StaticResource SaSpace16}", 3)]
    public void TheIdentityRows_Wrap_WithTheSameGapOnOneLine(string name, string spacing, int children)
    {
        var row = Named(Page, name);
        Assert.Equal("SaWrapPanel", row.Name.LocalName);
        Assert.Equal(spacing, (string?)row.Attribute("Spacing"));
        Assert.NotNull(row.Attribute("LineSpacing"));
        Assert.Equal(children, row.Elements().Count());
    }

    [Fact]
    public void TheIdentitySubtitle_Wraps_StopsAtTwoLines_AndKeepsTheWholeSubtitleAsTheToolTip()
    {
        var subtitle = Page.Descendants().Single(e => e.Name.LocalName == "TextBlock" && (string?)e.Attribute("Text") == "{Binding HeaderSubtitle}");
        Assert.Equal("Wrap", (string?)subtitle.Attribute("TextWrapping"));
        Assert.Equal("2", (string?)subtitle.Attribute("MaxLines")); // the address can be long
        Assert.Equal("CharacterEllipsis", (string?)subtitle.Attribute("TextTrimming"));
        Assert.Equal("{Binding HeaderSubtitle}", (string?)subtitle.Attribute("ToolTipService.ToolTip"));
    }

    [Theory]
    [InlineData(true, "a-very-long-host-name.example.internal.lan:2222", "a-very-long-host-name.example.internal.lan:2222")]
    [InlineData(false, "192.168.1.10", null)] // not cut: no tooltip
    [InlineData(true, "", null)]
    [InlineData(true, null, null)]
    public void ACutValueOrDetail_HasItsWholeTextAsTheToolTip_AndOnlyThen(bool isTrimmed, string? text, string? expected) =>
        Assert.Equal(expected, ServerMonitor.App.Controls.Primitives.SaTrimmedTextRules.ToolTipFor(isTrimmed, text));

    [Theory]
    [InlineData("Controls/Primitives/SaKeyValueRow.cs", "_value")]
    [InlineData("Controls/Primitives/SaListRow.cs", "_detail")]
    public void TheCappedText_UpdatesItsToolTip_WhenItsCutChanges(string file, string field)
    {
        var source = File.ReadAllText(AppSourceTree.Full(file));
        Assert.Contains($"{field}.IsTextTrimmedChanged += ", source, StringComparison.Ordinal);
        Assert.Contains($"{field}.IsTextTrimmedChanged -= ", source, StringComparison.Ordinal);
        Assert.Contains($"ToolTipService.SetToolTip({field}, SaTrimmedTextRules.ToolTipFor({field}.IsTextTrimmed, ", source, StringComparison.Ordinal);
    }

    [Fact]
    public void TheInfoStrips_WrapEveryLabelAndValue_InTheirColumn()
    {
        // The strip with a reading (Margin 4,0) and the first-reading card's strip: three label / value columns each.
        var strips = Page.Descendants().Where(e => e.Name.LocalName == "Grid" && e.Elements().Count(c => c.Name.LocalName == "StackPanel") == 3
            && e.Descendants().Any(t => (string?)t.Attribute(AppSourceTree.Xaml + "Uid") == "ServerDetailUptimeLabel")).ToList();
        Assert.Equal(2, strips.Count);
        var texts = strips.SelectMany(s => s.Descendants().Where(e => e.Name.LocalName == "TextBlock")).ToList();
        Assert.Equal(10, texts.Count); // 3 labels + 3 values, and 3 labels + the interval (the other two are skeletons)
        Assert.All(texts, t =>
        {
            Assert.Equal("Wrap", (string?)t.Attribute("TextWrapping"));
            Assert.Null(t.Attribute("TextTrimming"));
        });
    }

    [Fact]
    public void TheCollectingCard_IsAtLeastTheMetricCardHeight_AndItsLabelsWrap()
    {
        var card = Page.Descendants().Single(e => e.Name.LocalName == "Border"
            && e.Descendants().Any(t => (string?)t.Attribute(AppSourceTree.Xaml + "Uid") == "ServerDetailCollectingTitle"));
        Assert.Equal("216", (string?)card.Attribute("MinHeight"));
        Assert.Null(card.Attribute("Height"));
        Assert.All(card.Descendants().Where(e => e.Name.LocalName == "TextBlock"), t => Assert.Equal("Wrap", (string?)t.Attribute("TextWrapping")));
    }
}
