using System.Xml.Linq;
using ServerMonitor.App.Controls.Primitives;
using Windows.Foundation;

namespace ServerMonitor.App.Tests.Architecture;

/// <summary>
/// SVA-73, the last screens outside Compact at a larger Windows text size: the sidebar brand row grows and the cut
/// destination names show a tooltip; the Overview health label grows and its chips wrap; the Servers table follows
/// the text size to its narrower layouts while its margins follow the real width; the Settings data buttons wrap;
/// the passphrase hint ends with an ellipsis; the onboarding main button wraps. Nothing changes at 100 %.
/// (The History range padding is covered in Ui6C2ContractTests.)
/// </summary>
public sealed class SmallScreensTextScaleTests
{
    private static readonly XNamespace PrimitivesNs = "using:ServerMonitor.App.Controls.Primitives";

    private static string? Attr(XElement e, string name) => (string?)e.Attribute(name);

    private static string? XName(XElement e) => (string?)e.Attribute(AppSourceTree.Xaml + "Name");

    private static XElement Named(XDocument d, string name) => d.Descendants().Single(e => XName(e) == name);

    /// <summary>
    /// The button keeps its tier's shape: no local Height on the button itself (Ui10PolishGuardTests F06), but a
    /// page-local style based on the tier that turns the tier's Height into its minimum, so it is exact at 100 % and grows.
    /// </summary>
    private static void AssertGrowsFromItsTier(XDocument d, XElement button, string tier, string minHeight)
    {
        Assert.Null(button.Attribute("Height"));
        Assert.Null(button.Attribute("MinHeight"));
        AssertStyleGrowsFromItsTier(d, Attr(button, "Style")!.Replace("{StaticResource ", "").TrimEnd('}'), tier, minHeight);
    }

    private static void AssertStyleGrowsFromItsTier(XDocument d, string key, string tier, string minHeight)
    {
        var style = d.Descendants().Single(e => e.Name.LocalName == "Style" && (string?)e.Attribute(AppSourceTree.Xaml + "Key") == key);
        Assert.Equal("{StaticResource " + tier + "}", Attr(style, "BasedOn"));
        string? Setter(string property) => style.Elements().Where(e => Attr(e, "Property") == property).Select(e => Attr(e, "Value")).SingleOrDefault();
        Assert.Equal("Auto", Setter("Height"));
        Assert.Equal(minHeight, Setter("MinHeight"));
        Assert.Null(Setter("CornerRadius"));
    }

    [Fact]
    public void TheSidebarBrandRow_GrowsFrom44_AndTheDestinationNamesShowTheirToolTipWhenCut()
    {
        var sidebar = AppSourceTree.LoadXaml("Controls/SaSidebar.xaml");
        var first = Named(sidebar, "NavGrid").Descendants().First(e => e.Name.LocalName == "RowDefinition");
        Assert.Equal("Auto", Attr(first, "Height"));
        Assert.Equal("44", Attr(first, "MinHeight"));
        Assert.Null(Named(sidebar, "BrandText").Attribute(PrimitivesNs + "SaTextScale.FixedSlot"));
        foreach (var label in new[] { "OverviewLabel", "ServersLabel", "HistoryLabel", "SettingsLabel" })
        {
            var text = Named(sidebar, label);
            Assert.Equal("CharacterEllipsis", Attr(text, "TextTrimming"));
            Assert.Equal("True", (string?)text.Attribute(PrimitivesNs + "SaTrimmedToolTip.IsEnabled"));
        }
    }

    [Fact]
    public void TheOverviewHealthLabel_GrowsFrom20_AndTheChipsWrap()
    {
        var overview = AppSourceTree.LoadXaml("Views/DashboardPage.xaml");
        var label = overview.Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Uid") == "OverviewHealthLabel");
        Assert.Null(label.Attribute(PrimitivesNs + "SaTextScale.FixedSlot"));
        Assert.Null(Attr(label.Parent!, "Height"));
        Assert.Equal("20", Attr(label.Parent!, "MinHeight"));
        var chips = overview.Descendants().Single(e => e.Name.LocalName == "ItemsRepeater" && Attr(e, "ItemTemplate") == "{StaticResource HealthChipTemplate}");
        var layout = chips.Descendants().Single(e => e.Name.LocalName == "SaWrapLayout");
        Assert.Equal("{StaticResource SaSpace20}", Attr(layout, "Spacing"));
        Assert.DoesNotContain(chips.Descendants(), e => e.Name.LocalName == "StackLayout");
    }

    [Fact]
    public void TheWrapLayout_KeepsOneLineWhileItFits_ExactlyLikeAHorizontalStack()
    {
        var sizes = new[] { new Size(80, 23), new Size(90, 20), new Size(70, 23) };
        var (slots, extent) = WrapLayoutMath.Place(sizes, 400, 20, 8);
        Assert.Equal(new[] { 0d, 100d, 210d }, slots.Select(s => s.X));
        Assert.All(slots, s => { Assert.Equal(0, s.Y); Assert.Equal(23, s.Height); });
        Assert.Equal(new Size(280, 23), extent);
        // Exactly the width still fits (the 0.5 is layout rounding).
        Assert.Equal(0, WrapLayoutMath.Place(sizes, 280, 20, 8).Slots[2].Y);
    }

    [Fact]
    public void TheWrapLayout_StartsANewLine_WhenTheNextItemWouldEndPastTheWidth()
    {
        var sizes = new[] { new Size(150, 30), new Size(150, 40), new Size(500, 20), new Size(10, 10) };
        var (slots, extent) = WrapLayoutMath.Place(sizes, 300, 20, 8);
        Assert.Equal(new Rect(0, 0, 150, 30), slots[0]);
        Assert.Equal(new Rect(0, 38, 150, 40), slots[1]);
        // Wider than the whole width: a line of its own, never an empty line before it.
        Assert.Equal(new Rect(0, 86, 500, 20), slots[2]);
        Assert.Equal(new Rect(0, 114, 10, 10), slots[3]);
        Assert.Equal(new Size(500, 124), extent);
        Assert.Equal(new Size(0, 0), WrapLayoutMath.Place([], 320, 20, 8).Extent);
        Assert.Single(WrapLayoutMath.Place([new Size(10, 10), new Size(10, 10)], double.PositiveInfinity, 20, 8).Slots.Select(s => s.Y).Distinct());
    }

    [Fact]
    public void TheServersTable_FollowsTheTextSize_AndItsMarginsFollowTheRealWidth()
    {
        var servers = AppSourceTree.LoadXaml("Views/ServersPage.xaml");
        var groups = servers.Descendants().Where(e => e.Name.LocalName == "VisualStateGroup").ToList();
        var width = groups.Single(g => XName(g) == "WidthStates").Descendants().Where(e => e.Name.LocalName == "SaContentWidthTrigger").ToList();
        Assert.Equal(4, width.Count);
        Assert.All(width, t => Assert.Equal("True", Attr(t, "ScalesWithText")));
        var margins = groups.Single(g => XName(g) == "MarginStates");
        Assert.All(margins.Descendants().Where(e => e.Name.LocalName == "SaContentWidthTrigger"), t => Assert.Null(Attr(t, "ScalesWithText")));
        var padding = Assert.Single(servers.Descendants(), e => e.Name.LocalName == "Setter" && Attr(e, "Target") == "PageRoot.Padding");
        Assert.Equal("CompactMargins", XName(padding.Ancestors().First(e => e.Name.LocalName == "VisualState")));
        Assert.Equal("640", Attr(padding.Ancestors().First(e => e.Name.LocalName == "VisualState").Descendants().Single(e => e.Name.LocalName == "SaContentWidthTrigger"), "MaxWidth"));
    }

    [Fact]
    public void TheSettingsDataButtons_WrapTheirTextAndTheirRow()
    {
        var data = AppSourceTree.LoadXaml("Views/SettingsDataPage.xaml");
        var reset = Named(data, "ResetIgnoredButton");
        AssertGrowsFromItsTier(data, reset, "SaPillButtonSmallStyle", "36");
        Assert.Equal("True", (string?)reset.Attribute(PrimitivesNs + "SaButtonText.Wraps"));
        var backup = Named(data, "BackupActions");
        Assert.Equal("SaWrapPanel", backup.Name.LocalName);
        Assert.Equal("{StaticResource SaSpace12}", Attr(backup, "Spacing"));
        Assert.Equal(2, backup.Elements().Count(e => e.Name.LocalName == "Button"));
    }

    [Fact]
    public void TheOnboardingMainButton_WrapsAndGrowsFrom44()
    {
        var onboarding = AppSourceTree.LoadXaml("Controls/OnboardingView.xaml");
        var next = Named(onboarding, "NextButton");
        AssertGrowsFromItsTier(onboarding, next, "SaOnboardingPrimaryButtonStyle", "44");
        Assert.Equal("True", (string?)next.Attribute(PrimitivesNs + "SaButtonText.Wraps"));
        // The last step swaps the button to its secondary look: the view's own growing variant, never the app's fixed one.
        AssertStyleGrowsFromItsTier(onboarding, "OnboardingGrowingSecondaryButtonStyle", "SaOnboardingSecondaryButtonStyle", "44");
        var code = AppSourceTree.CodeWithoutComments("Controls/OnboardingView.xaml.cs");
        Assert.Contains("NextButton.Style = (Style)Resources[step == 3 ? \"OnboardingGrowingSecondaryButtonStyle\" : \"OnboardingGrowingPrimaryButtonStyle\"];", code, StringComparison.Ordinal);
        Assert.DoesNotContain("NextButton.Style = (Style)Application.Current.Resources", code, StringComparison.Ordinal);
    }

    [Fact]
    public void TheButtonTextWrap_SetsWholeWordWrappingOnTheTemplatePresenter()
    {
        var code = AppSourceTree.CodeWithoutComments("Controls/Primitives/SaButtonText.cs");
        Assert.Contains("child is ContentPresenter { Name: \"ContentPresenter\" } presenter", code, StringComparison.Ordinal);
        Assert.Contains("presenter.TextWrapping = TextWrapping.WrapWholeWords;", code, StringComparison.Ordinal);
        Assert.Contains("button.Loaded -= OnLoaded;", code, StringComparison.Ordinal);
        Assert.Contains("button.RegisterPropertyChangedCallback(Control.TemplateProperty,", code, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePassphraseHint_WrapsInsideTheField_AndTheFieldGrowsFrom40()
    {
        var forms = AppSourceTree.LoadXaml("Styles/Components/Sa.Forms.xaml");
        var template = forms.Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Key") == "SaPasswordBoxTemplate");
        var hint = template.Descendants().Single(e => XName(e) == "PlaceholderTextContentPresenter");
        Assert.Equal("{TemplateBinding PlaceholderText}", Attr(hint, "Content"));
        var text = hint.Descendants().Single(e => e.Name.LocalName == "TextBlock");
        Assert.Equal("{Binding}", Attr(text, "Text"));
        // The hint is never cut silently: it wraps onto a second line; the ellipsis is left only for one word wider than the field.
        Assert.Equal("WrapWholeWords", Attr(text, "TextWrapping"));
        Assert.Equal("CharacterEllipsis", Attr(text, "TextTrimming"));
        Assert.Null(Attr(text, "MaxLines"));

        // The style grows from 40 instead of fixing it (the editor swaps between this style and its error style in code,
        // so the shared style carries it, and the error style inherits it).
        var style = forms.Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Key") == "SaPasswordBoxStyle");
        var setters = style.Elements().Where(e => e.Name.LocalName == "Setter").ToDictionary(e => Attr(e, "Property")!, e => Attr(e, "Value"));
        Assert.False(setters.ContainsKey("Height"));
        Assert.Equal("40", setters["MinHeight"]);
        Assert.Equal("14,0,44,0", setters["Padding"]);
        var error = forms.Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Key") == "SaPasswordBoxErrorStyle");
        Assert.DoesNotContain(error.Elements(), e => Attr(e, "Property") is "Height" or "MinHeight");
    }
}
