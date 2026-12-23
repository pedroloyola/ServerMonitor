using System.Xml.Linq;

namespace ServerMonitor.App.Tests.Architecture;

/// <summary>
/// SVA-73. History at a larger Windows text size: the width states compare the width divided by the text scale, the
/// back button and the server selector grow from their Figma heights instead of cutting their text, and the server
/// name, its address and the back title stop at one line with their whole text as the tooltip while cut.
/// (The range track and the chart axis are covered in Ui6C2ContractTests and HistoryChartAxisLayoutTests.)
/// </summary>
public sealed class HistoryTextScaleTests
{
    private static readonly XDocument Page = AppSourceTree.LoadXaml("Views/HistoryPage.xaml");
    private static readonly XDocument Forms = AppSourceTree.LoadXaml("Styles/Components/Sa.Forms.xaml");
    private static readonly XNamespace PrimitivesNs = "using:ServerMonitor.App.Controls.Primitives";

    private static string? Attr(XElement e, string name) => (string?)e.Attribute(name);

    [Fact]
    public void TheWidthStates_ScaleWithTheText()
    {
        var triggers = Page.Descendants().Where(e => e.Name.LocalName == "SaContentWidthTrigger").ToList();
        Assert.Equal(3, triggers.Count);
        Assert.All(triggers, t => Assert.Equal("True", Attr(t, "ScalesWithText")));
    }

    [Fact]
    public void TheBackButton_GrowsFromItsFigmaHeight_AndItsTitleShowsItsToolTipWhenCut()
    {
        var back = Page.Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Uid") == "HistoryBackButton");
        Assert.Null(back.Attribute("Height"));
        Assert.Equal("22", Attr(back, "MinHeight"));
        var title = back.Descendants().Single(e => e.Name.LocalName == "TextBlock");
        Assert.Equal("CharacterEllipsis", Attr(title, "TextTrimming"));
        Assert.Equal("True", (string?)title.Attribute(PrimitivesNs + "SaTrimmedToolTip.IsEnabled"));
    }

    [Fact]
    public void TheRichSelector_GrowsFromItsFigmaHeight_AndItsLinesShowTheirToolTipWhenCut()
    {
        var style = Forms.Descendants().Single(e => e.Name.LocalName == "Style" && (string?)e.Attribute(AppSourceTree.Xaml + "Key") == "SaSelectorRichStyle");
        var setters = style.Elements().Where(e => e.Name.LocalName == "Setter").ToDictionary(e => Attr(e, "Property")!, e => Attr(e, "Value"));
        Assert.Equal("NaN", setters["Height"]);   // lifts the 40 of SaSelectorFieldStyle
        Assert.Equal("52", setters["MinHeight"]);

        var template = Forms.Descendants().Single(e => e.Name.LocalName == "DataTemplate" && (string?)e.Attribute(AppSourceTree.Xaml + "Key") == "SaSelectorRichItemTemplate");
        var lines = template.Descendants().Where(e => e.Name.LocalName == "TextBlock").ToList();
        Assert.Equal(["{Binding Name}", "{Binding Subtitle}"], lines.Select(l => Attr(l, "Text")));
        Assert.All(lines, l =>
        {
            Assert.Equal("1", Attr(l, "MaxLines"));
            Assert.Equal("CharacterEllipsis", Attr(l, "TextTrimming"));
            Assert.Equal("True", (string?)l.Attribute(PrimitivesNs + "SaTrimmedToolTip.IsEnabled"));
        });
    }
}
