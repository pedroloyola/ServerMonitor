using System.Xml.Linq;

namespace ServerMonitor.App.Tests.Architecture;

/// <summary>
/// SVA-73. Services and containers at a larger Windows text size: the rows grow from their Figma 64 instead of cutting
/// their two lines, the card titles wrap beside their badge, a section state taller than its card scrolls inside it,
/// the info notice and the breadcrumb wrap in their width, and the search hint stops at the field's edge. The names,
/// images and descriptions come from the server, so each stops at 2 lines with an ellipsis and its whole text as the
/// tooltip while it is cut.
/// </summary>
public sealed class WorkloadsTextScaleTests
{
    private static readonly XDocument Page = AppSourceTree.LoadXaml("Views/WorkloadsPage.xaml");
    private static readonly XDocument Primitives = AppSourceTree.LoadXaml("Styles/Components/Sa.Primitives.xaml");
    private static readonly XDocument Forms = AppSourceTree.LoadXaml("Styles/Components/Sa.Forms.xaml");

    private static readonly XNamespace PrimitivesNs = "using:ServerMonitor.App.Controls.Primitives";

    private static string? Attr(XElement e, string name) => (string?)e.Attribute(name);

    private static XElement RowTemplate(string key) => Page.Descendants()
        .Single(e => e.Name.LocalName == "DataTemplate" && (string?)e.Attribute(AppSourceTree.Xaml + "Key") == key);

    [Theory]
    [InlineData("ContainerRowTemplate", "{x:Bind Name}", "{x:Bind Image}")]
    [InlineData("ServiceRowTemplate", "{x:Bind Name}", "{x:Bind Description}")]
    public void TheRowText_GrowsFromItsFigmaHeight_AndStopsAtTwoLinesWithItsToolTip(string key, string first, string second)
    {
        var template = RowTemplate(key);
        var stack = template.Descendants().Single(e => e.Name.LocalName == "StackPanel" && Attr(e, "Grid.Column") == "1");
        Assert.Equal("40", Attr(stack, "MinHeight"));
        Assert.Null(stack.Attribute("Height"));
        Assert.DoesNotContain(template.Descendants(), e => e.Attributes().Any(a => a.Name.LocalName == "SaTextScale.FixedSlot"));

        foreach (var binding in new[] { first, second })
        {
            var text = stack.Elements().Single(e => e.Name.LocalName == "TextBlock" && Attr(e, "Text") == binding);
            Assert.Equal("Wrap", Attr(text, "TextWrapping"));
            Assert.Equal("2", Attr(text, "MaxLines"));
            Assert.Equal("CharacterEllipsis", Attr(text, "TextTrimming"));
            Assert.Equal("True", (string?)text.Attribute(PrimitivesNs + "SaTrimmedToolTip.IsEnabled"));
        }
    }

    [Theory]
    [InlineData("WorkloadDockerSectionTitle")]
    [InlineData("WorkloadServicesSectionTitle")]
    public void TheCardTitle_WrapsInItsOwnColumn_BesideTheBadge(string uid)
    {
        var title = Page.Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Uid") == uid);
        var header = title.Parent!;
        Assert.Equal("Grid", header.Name.LocalName);
        Assert.Equal(["*", "Auto"], header.Descendants().Where(e => e.Name.LocalName == "ColumnDefinition").Select(c => Attr(c, "Width")));
        Assert.Equal("{StaticResource SaSpace12}", Attr(header, "ColumnSpacing"));
        Assert.Null(title.Attribute("Grid.Column"));
        Assert.Equal("Wrap", Attr(title, "TextWrapping"));
        var badge = header.Elements().Single(e => e.Name.LocalName == "TextBlock" && e != title);
        Assert.Equal("1", Attr(badge, "Grid.Column"));
    }

    [Theory]
    [InlineData("WorkloadContainerColumnName", "WorkloadContainerColumnState")]
    [InlineData("WorkloadServiceColumnName", "WorkloadServiceColumnState")]
    public void TheColumnHeaders_WrapInEqualHalves_InsteadOfTheStateDrawingOverTheName(string nameUid, string stateUid)
    {
        var name = Page.Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Uid") == nameUid);
        var state = Page.Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Uid") == stateUid);
        var grid = name.Parent!;
        Assert.Same(grid, state.Parent);
        Assert.Equal(["*", "*"], grid.Descendants().Where(e => e.Name.LocalName == "ColumnDefinition").Select(c => Attr(c, "Width")));
        Assert.Null(name.Attribute("Grid.Column"));
        Assert.Null(name.Attribute("Grid.ColumnSpan"));
        Assert.Equal("1", Attr(state, "Grid.Column"));
        Assert.Equal("Wrap", Attr(name, "TextWrapping"));
        Assert.Equal("Wrap", Attr(state, "TextWrapping"));
        Assert.Equal("Right", Attr(state, "HorizontalAlignment"));
        Assert.Equal("Right", Attr(state, "TextAlignment"));
        Assert.Null(name.Attribute("TextTrimming"));
        Assert.Null(state.Attribute("TextTrimming"));
        Assert.Equal("{StaticResource SaDataTableCompactHeaderStyle}", Attr(grid.Parent!, "Style"));   // MinHeight 28: it grows
    }

    [Theory]
    [InlineData("ShowDockerContainers", 5, "DockerStateScroll")]
    [InlineData("ShowServicesList", 4, "ServicesStateScroll")]
    public void TheSectionStates_ScrollInsideTheCard_OnlyWhileTheListIsHidden(string listFlag, int states, string name)
    {
        var wrapper = Page.Descendants().Single(e => e.Name.LocalName == "ScrollViewer"
            && Attr(e, "Visibility") == $"{{Binding {listFlag}, Converter={{StaticResource BooleanToVisibilityConverter}}, ConverterParameter=Invert}}");
        Assert.Equal("Auto", Attr(wrapper, "VerticalScrollBarVisibility"));
        Assert.Equal("Disabled", Attr(wrapper, "HorizontalScrollBarVisibility"));
        Assert.Equal("Center", Attr(wrapper, "VerticalContentAlignment")); // centred as before when it fits
        Assert.Equal("Raw", Attr(wrapper, "AutomationProperties.AccessibilityView")); // takes no name from an action inside
        Assert.Equal(name, (string?)wrapper.Attribute(AppSourceTree.Xaml + "Name"));
        Assert.Equal("False", Attr(wrapper, "IsTabStop")); // no extra keyboard stop; the state's own button is one
        // Medium/Narrow: the page scrolls, so this one turns off like the lists' (the wheel and the keyboard reach the page).
        foreach (var state in new[] { "Medium", "Narrow" })
        {
            var setters = Page.Descendants().Single(e => e.Name.LocalName == "VisualState" && (string?)e.Attribute(AppSourceTree.Xaml + "Name") == state)
                .Descendants().Where(e => e.Name.LocalName == "Setter").ToDictionary(e => Attr(e, "Target")!, e => Attr(e, "Value"));
            Assert.Equal("Enabled", setters["PageScroll.VerticalScrollMode"]);
            Assert.Equal("Disabled", setters[name + ".VerticalScrollMode"]);
            Assert.Equal("Disabled", setters[name + ".VerticalScrollBarVisibility"]);
        }
        var grid = Assert.Single(wrapper.Elements());
        Assert.Equal("Grid", grid.Name.LocalName);
        Assert.Equal(states, grid.Elements().Count(e => e.Name.LocalName == "SaEmptyState"));
        Assert.All(grid.Elements(), e => Assert.Equal("SaEmptyState", e.Name.LocalName));
        // The no-results text shows over the visible list, so it stays outside the wrapper.
        Assert.Equal(wrapper.Parent, Page.Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Name") == (listFlag == "ShowDockerContainers" ? "DockerNoResultsText" : "ServicesNoResultsText")).Parent);
    }

    [Fact]
    public void TheInfoNotice_WrapsItsMessageInTheNoticeWidth()
    {
        var template = Primitives.Descendants().Single(e => e.Name.LocalName == "ControlTemplate" && Attr(e, "TargetType") == "primitives:SaInlineNotice");
        var layout = template.Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Name") == "PART_InfoLayout");
        Assert.Equal("Grid", layout.Name.LocalName);
        Assert.Equal(["Auto", "*"], layout.Descendants().Where(e => e.Name.LocalName == "ColumnDefinition").Select(c => Attr(c, "Width")));
        var message = layout.Elements().Single(e => e.Name.LocalName == "TextBlock");
        Assert.Equal("1", Attr(message, "Grid.Column"));
        Assert.Equal("Wrap", Attr(message, "TextWrapping"));
    }

    [Fact]
    public void ThePageSearchHint_StopsAtTheFieldEdge_AndThePillFieldIsUnchanged()
    {
        XElement Presenter(string key) => Forms.Descendants().Single(e => e.Name.LocalName == "ControlTemplate" && (string?)e.Attribute(AppSourceTree.Xaml + "Key") == key)
            .Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Name") == "PlaceholderTextContentPresenter");

        var page = Presenter("SaPageSearchFieldTemplate");
        Assert.Equal("Stretch", Attr(page, "HorizontalContentAlignment"));
        var hint = page.Descendants().Single(e => e.Name.LocalName == "TextBlock");
        Assert.Equal("{Binding}", Attr(hint, "Text"));
        Assert.Null(hint.Parent!.Attribute(AppSourceTree.Xaml + "DataType"));
        Assert.Equal("CharacterEllipsis", Attr(hint, "TextTrimming"));
        Assert.Equal("NoWrap", Attr(hint, "TextWrapping"));

        var pill = Presenter("SaPillSearchFieldTemplate");
        Assert.Null(pill.Attribute("HorizontalContentAlignment"));
        Assert.Empty(pill.Elements());
    }

    [Fact]
    public void TheTemplatedToolTip_FollowsBothTheCutAndTheText_WithTheSharedRule()
    {
        var code = AppSourceTree.CodeWithoutComments("Controls/Primitives/SaTrimmedToolTip.cs");
        Assert.Contains("text.IsTextTrimmedChanged += OnTrimmedChanged;", code, StringComparison.Ordinal);
        Assert.Contains("text.IsTextTrimmedChanged -= OnTrimmedChanged;", code, StringComparison.Ordinal);
        Assert.Contains("RegisterPropertyChangedCallback(TextBlock.TextProperty, OnTextChanged)", code, StringComparison.Ordinal);
        Assert.Contains("UnregisterPropertyChangedCallback(TextBlock.TextProperty, token)", code, StringComparison.Ordinal);
        Assert.Contains("ToolTipService.SetToolTip(text, SaTrimmedTextRules.ToolTipFor(text.IsTextTrimmed, text.Text));", code, StringComparison.Ordinal);
    }
}
