using System.Xml.Linq;

namespace ServerMonitor.App.Tests.Architecture;

/// <summary>
/// SVA-82: while a local network search runs on the empty Overview, its line ("Looking for SSH servers…") sat in a
/// horizontal StackPanel, which measures its children with unlimited width, so the text never wrapped and was cut in a
/// narrow window at a larger text size. The row is now a centred Grid whose text column wraps; at 100 % it keeps the
/// same look: a 14 px spinner, 8 px apart from the text, both centred. Layout cannot run without a XAML runtime, so the
/// structure is pinned at the source.
/// </summary>
public sealed class OverviewSearchingRowWrapTests
{
    private static string? Attr(XElement e, string name) => (string?)e.Attribute(name);

    private static XElement Named(XDocument d, string name) =>
        d.Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Name") == name);

    [Fact]
    public void TheOverviewSearchingRow_WrapsItsText_AndKeepsTheSpinnerBesideIt()
    {
        var page = AppSourceTree.LoadXaml("Views/DashboardPage.xaml");
        var row = Named(page, "EmptyDiscoverySearchingRow");

        Assert.Equal("Grid", row.Name.LocalName);
        Assert.Equal("Center", Attr(row, "HorizontalAlignment"));
        Assert.Equal("{StaticResource SaSpace8}", Attr(row, "ColumnSpacing"));
        Assert.Equal("{x:Bind ViewModel.IsSearchingLocalNetwork, Mode=OneWay}", Attr(row, "Visibility"));
        Assert.Equal(
            new string?[] { "Auto", "*" },
            row.Descendants().Where(e => e.Name.LocalName == "ColumnDefinition").Select(e => Attr(e, "Width")));

        var spinner = Assert.Single(row.Elements(), e => e.Name.LocalName == "ProgressRing");
        Assert.Null(spinner.Attribute("Grid.Column"));
        Assert.Equal("14", Attr(spinner, "Width"));
        Assert.Equal("14", Attr(spinner, "Height"));
        Assert.Equal("Center", Attr(spinner, "VerticalAlignment"));

        var text = Named(page, "EmptyDiscoverySearchingText");
        Assert.Same(row, text.Parent);
        Assert.Equal("DashboardEmptyDiscoverySearching", (string?)text.Attribute(AppSourceTree.Xaml + "Uid"));
        Assert.Equal("1", Attr(text, "Grid.Column"));
        Assert.Equal("Wrap", Attr(text, "TextWrapping"));
        Assert.Null(text.Attribute("MaxLines"));
        Assert.Null(text.Attribute("TextTrimming"));
    }

    /// <summary>
    /// The same cause anywhere a person can see it: a wrapping text directly in a horizontal StackPanel never wraps.
    /// The QA gallery is a developer tool and is left out.
    /// </summary>
    [Fact]
    public void NoScreen_PutsAWrappingTextDirectlyInAHorizontalStackPanel()
    {
        var found = AppSourceTree.Files(".xaml")
            .Where(path => !path.StartsWith("Qa/", StringComparison.OrdinalIgnoreCase))
            .SelectMany(path => AppSourceTree.LoadXaml(path).Descendants()
                .Where(e => e.Name.LocalName == "StackPanel" && Attr(e, "Orientation") == "Horizontal")
                .SelectMany(panel => panel.Elements())
                .Where(e => e.Name.LocalName == "TextBlock" && Attr(e, "TextWrapping") is "Wrap" or "WrapWholeWords")
                .Select(e => path + ": " + ((string?)e.Attribute(AppSourceTree.Xaml + "Uid") ?? (string?)e.Attribute(AppSourceTree.Xaml + "Name") ?? "?")))
            .ToList();

        Assert.Empty(found);
    }
}
