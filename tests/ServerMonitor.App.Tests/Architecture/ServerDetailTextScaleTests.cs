using System.Xml.Linq;

namespace ServerMonitor.App.Tests.Architecture;

/// <summary>
/// SVA-73. Server detail at a larger Windows text size: the breadcrumb, the identity row, the info strips, the Ligação
/// key/value rows and the Explorar rows grow or wrap instead of cutting their text. Each is one line at 100 %, where the
/// layout is the Figma one; these pin that no slot there goes back to a fixed height or a cut.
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
        var row = Template("SaBreadcrumb").Descendants().Single(e => e.Name.LocalName == "StackPanel");
        Assert.Equal("22", (string?)row.Attribute("MinHeight"));
        Assert.Null(row.Attribute("Height"));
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
        // Stacked keeps its layout: the value sits under the key, and the second column stays Auto (empty).
        Assert.Equal("Auto", (string?)Named(template, "ValueColumn").Attribute("Width"));
    }

    [Fact]
    public void TheRichListRowDetail_Wraps_AndIsNeverTrimmed()
    {
        var detail = Named(Template("SaListRow"), "PART_Detail");
        Assert.Equal("Wrap", (string?)detail.Attribute("TextWrapping"));
        Assert.Null(detail.Attribute("TextTrimming"));
    }

    [Fact]
    public void TheIdentitySubtitle_Wraps_AndIsNeverTrimmed()
    {
        var subtitle = Page.Descendants().Single(e => e.Name.LocalName == "TextBlock" && (string?)e.Attribute("Text") == "{Binding HeaderSubtitle}");
        Assert.Equal("Wrap", (string?)subtitle.Attribute("TextWrapping"));
        Assert.Null(subtitle.Attribute("TextTrimming"));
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
