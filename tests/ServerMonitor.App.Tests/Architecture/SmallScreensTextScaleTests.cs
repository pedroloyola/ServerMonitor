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

    /// <summary>SVA-84: the status line and the history buttons have children that are usually collapsed.</summary>
    [Fact]
    public void TheWrapPanel_GivesACollapsedChildNoRoomAndNoGap()
    {
        Size? a = new Size(80, 23), b = new Size(70, 20);
        var alone = WrapLayoutMath.Place([a.Value, b.Value], 400, 12, 8);
        foreach (var sizes in new Size?[][] { [a, null, b], [null, a, b], [a, b, null], [null, a, null, null, b] })
        {
            var (slots, extent) = WrapLayoutMath.PlaceShown(sizes, 400, 12, 8);
            Assert.Equal(alone.Extent, extent);
            Assert.Equal(sizes.Length, slots.Length);
            Assert.Equal(alone.Slots, slots.Where((_, i) => sizes[i] is not null));
            Assert.All(slots.Where((_, i) => sizes[i] is null), s => Assert.Equal(new Rect(0, 0, 0, 0), s));
        }

        // A collapsed child never starts a line either, and all collapsed is empty.
        Assert.Equal(new Size(80, 51), WrapLayoutMath.PlaceShown([a, null, b], 100, 12, 8).Extent);
        Assert.Equal(new Size(0, 0), WrapLayoutMath.PlaceShown([null, null], 100, 12, 8).Extent);
        var code = AppSourceTree.CodeWithoutComments("Controls/Primitives/SaWrapPanel.cs");
        Assert.Contains("child.Visibility == Visibility.Collapsed ? null : child.DesiredSize", code, StringComparison.Ordinal);
        Assert.Contains("WrapLayoutMath.PlaceShown(", code, StringComparison.Ordinal);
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
    public void TheHistoryButtons_WrapTheirTextAndTheirRow()
    {
        var data = AppSourceTree.LoadXaml("Views/SettingsDataPage.xaml");
        var actions = Named(data, "HistoryActions");
        Assert.Equal("SaWrapPanel", actions.Name.LocalName);
        Assert.Equal("{StaticResource SaSpace12}", Attr(actions, "Spacing"));
        Assert.Equal("{StaticResource SaSpace12}", Attr(actions, "LineSpacing"));
        foreach (var name in new[] { "ResetHistoryButton", "ClearHistoryButton" })
        {
            var button = Named(data, name);
            Assert.Same(actions, button.Parent);
            Assert.Equal("180", Attr(button, "MinWidth"));
            AssertGrowsFromItsTier(data, button, "SaPillButtonSmallDangerStyle", "36");
            Assert.Equal("True", (string?)button.Attribute(PrimitivesNs + "SaButtonText.Wraps"));
        }
    }

    /// <summary>SVA-84: only the password pill and its track grow; the key pill keeps the style's 34 and is centred.</summary>
    [Fact]
    public void ThePasswordPill_GrowsFrom34_InATrackThatGrowsFrom42_AndTheKeyPillStaysCentred()
    {
        var form = AppSourceTree.LoadXaml("Controls/ServerFormControl.xaml");
        XElement Pill(string uid) => form.Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Uid") == uid);
        var password = Pill("ServerEditorAuthPasswordOption");
        Assert.Equal("NaN", Attr(password, "Height"));
        Assert.Equal("34", Attr(password, "MinHeight"));
        var text = Pill("ServerEditorAuthPasswordOptionText");
        Assert.Equal("WrapWholeWords", Attr(text, "TextWrapping"));
        Assert.Equal("1", Attr(text, "Grid.Column"));
        Assert.Equal(["Auto", "*"], text.Parent!.Descendants().Where(e => e.Name.LocalName == "ColumnDefinition").Select(c => Attr(c, "Width")));

        var key = Pill("ServerEditorAuthKeyOption");
        Assert.Same(key.Parent, password.Parent);
        Assert.Null(Attr(key, "Height"));
        Assert.All(new[] { key, password }, pill =>
        {
            Assert.Equal("{StaticResource SaSegmentedPillItemStyle}", Attr(pill, "Style"));
            Assert.Null(Attr(pill, "VerticalAlignment"));
            Assert.Null(Attr(pill, "Margin"));
        });
        Assert.DoesNotContain(password.Parent!.Elements(), e => e.Name.LocalName == "Grid.RowDefinitions");

        var track = password.Ancestors().First(e => e.Name.LocalName == "Border");
        Assert.Equal("{StaticResource SaSegmentedPillTrackStyle}", Attr(track, "Style"));
        Assert.Equal("NaN", Attr(track, "Height"));
        Assert.Equal("42", Attr(track, "MinHeight"));
        // The shared styles keep their fixed tiers for every other selector.
        var forms = AppSourceTree.LoadXaml("Styles/Components/Sa.Forms.xaml");
        string? Height(string style) => forms.Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Key") == style)
            .Elements().Where(e => Attr(e, "Property") == "Height").Select(e => Attr(e, "Value")).SingleOrDefault();
        Assert.Equal("34", Height("SaSegmentedPillItemStyle"));
        Assert.Equal("42", Height("SaSegmentedPillTrackStyle"));
    }

    [Fact]
    public void TheKeyPicker_GivesItsNameTheButtonsWidth_SoItEndsInAnEllipsisInside()
    {
        var button = Named(AppSourceTree.LoadXaml("Controls/ServerFormControl.xaml"), "KeyPickerButton");
        Assert.Equal("Stretch", Attr(button, "HorizontalContentAlignment"));
        var text = button.Descendants().Single(e => XName(e) == "KeyPickerText");
        Assert.Equal("CharacterEllipsis", Attr(text, "TextTrimming"));
        Assert.Equal(["Auto", "*"], text.Parent!.Descendants().Where(e => e.Name.LocalName == "ColumnDefinition").Select(c => Attr(c, "Width")));
    }

    /// <summary>SVA-84: the hint is cut like the typed text, on one line, and the field height does not depend on it.</summary>
    [Fact]
    public void TheTextFieldHint_StopsAtTheFieldEdge_OnOneLine_AndTheFieldKeepsItsHeight()
    {
        var forms = AppSourceTree.LoadXaml("Styles/Components/Sa.Forms.xaml");
        XElement Keyed(string key) => forms.Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Key") == key);
        var hint = Keyed("SaTextFieldTemplate").Descendants().Single(e => XName(e) == "PlaceholderTextContentPresenter");
        Assert.Equal("Stretch", Attr(hint, "HorizontalContentAlignment"));
        Assert.Equal("{TemplateBinding PlaceholderText}", Attr(hint, "Content"));
        var text = hint.Descendants().Single(e => e.Name.LocalName == "TextBlock");
        Assert.Equal("{Binding}", Attr(text, "Text"));
        Assert.Equal("CharacterEllipsis", Attr(text, "TextTrimming"));
        Assert.Equal("NoWrap", Attr(text, "TextWrapping"));
        var style = forms.Descendants().Single(e => e.Name.LocalName == "Style"
            && e.Elements().Any(s => Attr(s, "Property") == "Template" && Attr(s, "Value") == "{StaticResource SaTextFieldTemplate}"));
        Assert.Contains(style.Elements(), s => Attr(s, "Property") == "Height");
        Assert.DoesNotContain(style.Elements(), s => Attr(s, "Property") == "MinHeight");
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
