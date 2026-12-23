using System.Globalization;
using System.Xml.Linq;
using ServerMonitor.App.Controls.Primitives;

namespace ServerMonitor.App.Tests.Architecture;

/// <summary>
/// SVA-21 PR A. One system subscription to the text size for the whole app; the Settings rows stack on the content
/// width divided by the text scale while the margins keep the real width; the Settings controls grow with their text
/// (the shared styles' fixed sizes are minimums on this page only).
/// </summary>
public sealed class TextScaleLayoutContractTests
{
    private static string? A(XElement e, string name) => (string?)e.Attribute(name);

    private static string? Name(XElement e) => (string?)e.Attribute(AppSourceTree.Xaml + "Name");

    private static string? Key(XElement e) => (string?)e.Attribute(AppSourceTree.Xaml + "Key");

    private static readonly XNamespace Primitives = "using:ServerMonitor.App.Controls.Primitives";

    private static XDocument Settings() => AppSourceTree.LoadXaml("Views/SettingsPage.xaml");

    private static XElement Group(XDocument page, string name) =>
        page.Descendants().Single(e => e.Name.LocalName == "VisualStateGroup" && Name(e) == name);

    [Fact]
    public void OnlyTheSharedSource_SubscribesToTheSystemTextSize()
    {
        var subscribers = AppSourceTree.Files(".cs")
            .Where(path => AppSourceTree.CodeWithoutComments(path).Contains("TextScaleFactorChanged", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(["Services/SystemTextScale.cs"], subscribers);
        var shared = AppSourceTree.CodeWithoutComments("Services/SystemTextScale.cs");
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(shared, @"TextScaleFactorChanged \+="));
        Assert.Contains("_settings.TextScaleFactorChanged += (sender, _) => source.OnSystemChanged(sender.TextScaleFactor);", shared, StringComparison.Ordinal);
        // The system raises it off the UI thread: the source is fed through the UI queue.
        Assert.Contains("DispatcherQueue.GetForCurrentThread()", shared, StringComparison.Ordinal);
        Assert.Contains("action => queue.TryEnqueue(() => action())", shared, StringComparison.Ordinal);
    }

    [Fact]
    public void TheLicencesDialog_ReadsTheSharedScale_AndLetsGoWhenClosed()
    {
        var code = AppSourceTree.CodeWithoutComments("Views/ThirdPartyLicensesDialog.xaml.cs");
        Assert.DoesNotContain("UISettings", code, StringComparison.Ordinal);
        Assert.Contains("ThirdPartyLicensesDialog : ContentDialog, ITextScaleListener", code, StringComparison.Ordinal);
        Assert.Contains("ThirdPartyLicensesLayout.NoticesAreaHeight(root.Size.Height, SystemTextScale.Shared.Scale)", code, StringComparison.Ordinal);
        var opened = code[code.IndexOf("private async void OnOpened", StringComparison.Ordinal)..];
        Assert.Contains("SystemTextScale.Shared.Subscribe(this);", opened[..opened.IndexOf("await ", StringComparison.Ordinal)], StringComparison.Ordinal);
        var closed = code[code.IndexOf("private void OnClosed", StringComparison.Ordinal)..];
        Assert.Contains("SystemTextScale.Shared.Unsubscribe(this);", closed[..closed.IndexOf("private ", 10, StringComparison.Ordinal)], StringComparison.Ordinal);
    }

    [Fact]
    public void TheTrigger_ListensToTheSharedSource_OnlyWhenItScalesWithText()
    {
        var code = AppSourceTree.CodeWithoutComments("Controls/Primitives/SaContentWidthTrigger.cs");
        Assert.Contains("SaContentWidthTrigger : StateTriggerBase, ITextScaleListener", code, StringComparison.Ordinal);
        Assert.Contains("if ((bool)e.NewValue) SystemTextScale.Shared.Subscribe(trigger);", code, StringComparison.Ordinal);
        Assert.Contains("else SystemTextScale.Shared.Unsubscribe(trigger);", code, StringComparison.Ordinal);
        Assert.Contains("void ITextScaleListener.OnTextScaleChanged(double scale) => Evaluate();", code, StringComparison.Ordinal);
        Assert.Contains("SetActive(Matches(Width, MinWidth, MaxWidth, ScalesWithText, ScalesWithText ? SystemTextScale.Shared.Scale : 1));", code, StringComparison.Ordinal);
        // Off by default: every other page keeps its breakpoints on the real width.
        Assert.Contains("new PropertyMetadata(false, ScalesWithTextChanged)", code, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1280, 1, true)]
    [InlineData(700, 1, true)]
    [InlineData(699, 1, false)]
    [InlineData(1400, 2, true)]
    [InlineData(1399, 2, false)]
    [InlineData(1399, double.NaN, true)]
    [InlineData(1399, 0.5, true)]
    public void TheWideRule_ComparesTheScaledWidth(double width, double scale, bool wide)
    {
        Assert.Equal(wide, SaContentWidthTrigger.Matches(width, 700, double.MaxValue, scalesWithText: true, scale));
        Assert.Equal(!wide, SaContentWidthTrigger.Matches(width, 0, 700, scalesWithText: true, scale));
        // Without ScalesWithText the scale is ignored.
        Assert.Equal(width >= 700, SaContentWidthTrigger.Matches(width, 700, double.MaxValue, scalesWithText: false, scale));
    }

    [Fact]
    public void TheSettingsRows_StackOnTheScaledWidth_AndTheMarginsFollowTheRealWidth()
    {
        var page = Settings();
        var width = Group(page, "WidthStates").Descendants().Where(e => e.Name.LocalName == "SaContentWidthTrigger").ToList();
        Assert.Equal(2, width.Count);
        Assert.All(width, t => Assert.Equal("True", A(t, "ScalesWithText")));
        Assert.All(width, t => Assert.Equal("700", A(t, "MinWidth") == "0" ? A(t, "MaxWidth") : A(t, "MinWidth")));
        var narrow = Group(page, "WidthStates").Descendants().Where(e => e.Name.LocalName == "Setter").Select(e => A(e, "Target")).ToList();
        Assert.DoesNotContain("PageRoot.Padding", narrow);
        foreach (var control in new[] { "ThemeControl", "LanguageControl", "BackgroundControl", "NotificationsControl", "CompactControl", "TopmostControl", "AutosaveText" })
        {
            Assert.Contains(control + ".(Grid.Row)", narrow);
            Assert.Contains(control + ".(Grid.Column)", narrow);
            Assert.Contains(control + ".HorizontalAlignment", narrow);
        }

        var margins = Group(page, "MarginStates");
        var marginTriggers = margins.Descendants().Where(e => e.Name.LocalName == "SaContentWidthTrigger").ToList();
        Assert.Equal(2, marginTriggers.Count);
        Assert.All(marginTriggers, t => Assert.Null(A(t, "ScalesWithText")));
        var compact = margins.Elements().Single(e => Name(e) == "CompactMargins");
        Assert.Equal("700", A(compact.Descendants().Single(e => e.Name.LocalName == "SaContentWidthTrigger"), "MaxWidth"));
        var padding = Assert.Single(page.Descendants(), e => e.Name.LocalName == "Setter" && A(e, "Target") == "PageRoot.Padding");
        Assert.Same(compact, padding.Ancestors().First(e => e.Name.LocalName == "VisualState"));
    }

    [Theory]
    [InlineData("SettingsThemeTrackStyle", "SaSegmentedThemeTrackStyle", "Height")]
    [InlineData("SettingsThemeItemStyle", "SaSegmentedThemeItemStyle", "Height")]
    [InlineData("SettingsSelectorPillStyle", "SaSelectorPillStyle", "Height")]
    [InlineData("SettingsPillButtonStyle", "SaPillButtonXSmallStyle", "Height")]
    [InlineData("SettingsDisclosureButtonStyle", "SaDisclosureButtonStyle", "Height")]
    public void TheSettingsControls_KeepTheSharedSizeAsAMinimum(string local, string shared, string property)
    {
        var style = Settings().Descendants().Single(e => e.Name.LocalName == "Style" && Key(e) == local);
        Assert.Equal("{StaticResource " + shared + "}", A(style, "BasedOn"));
        var setters = style.Elements().Where(e => e.Name.LocalName == "Setter").ToDictionary(e => A(e, "Property")!, e => A(e, "Value"));
        Assert.Equal("Auto", setters[property]);
        Assert.Equal(SharedSetter(shared, property), setters["Min" + property]);
    }

    [Fact]
    public void TheThemeItems_KeepAFixedWidth_SizedFromTheWidestMediumLabel_NeverDuringADrag()
    {
        // The theme track allows dragging: its items must not follow the predicted label's weight (Ui111 C-1). The
        // style keeps the shared fixed 88 (never Auto); the page sets one number for the three from the labels.
        var page = Settings();
        var style = page.Descendants().Single(e => e.Name.LocalName == "Style" && Key(e) == "SettingsThemeItemStyle");
        var properties = style.Elements().Where(e => e.Name.LocalName == "Setter").Select(e => A(e, "Property")).ToList();
        Assert.DoesNotContain("Width", properties);
        Assert.DoesNotContain("MinWidth", properties);
        Assert.Equal("88", SharedSetter("SaSegmentedThemeItemStyle", "Width"));
        Assert.DoesNotContain(page.Descendants(), e => A(e, "Style") == "{StaticResource SettingsThemeItemStyle}" && A(e, "Width") is not null);

        // The drag captures on the indicator's parent: the guard reads that element's captures.
        var host = page.Descendants().Single(e => (string?)e.Attribute(Primitives + "SaSlidingSelection.AllowDrag") == "True"
            && e.Ancestors().Any(a => Name(a) == "ThemeControl"));
        Assert.Equal("ThemeTrack", Name(host.Parent!));

        var code = AppSourceTree.CodeWithoutComments("Views/SettingsPage.xaml.cs");
        var size = Body(code, "private void SizeThemeItems()");
        Assert.Contains("if (ThemeTrack.PointerCaptures is { Count: > 0 })", size, StringComparison.Ordinal);
        Assert.Contains("foreach (var label in (TextBlock[])[ThemeSystemLabel, ThemeLightLabel, ThemeDarkLabel])", size, StringComparison.Ordinal);
        Assert.Contains("var width = SettingsThemeItemLayout.Width(widest);", size, StringComparison.Ordinal);
        Assert.Contains("foreach (var item in (RadioButton[])[ThemeSystemItem, ThemeLightItem, ThemeDarkItem])", size, StringComparison.Ordinal);
        Assert.Contains("label.FontWeight = Microsoft.UI.Text.FontWeights.Medium;", Body(code, "private static double MediumWidth(TextBlock label)"), StringComparison.Ordinal);
        Assert.Contains("ThemeTrack.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, _) => SizeThemeItemsIfPending()), handledEventsToo: true);", code, StringComparison.Ordinal);
        // Sized on load and on a scale change only: never from a size change, so a drag or a resize never moves them.
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(code, @"\bSizeThemeItems\(\);").Count);
        Assert.Contains("DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, SizeThemeItems);", Body(code, "private void SizeThemeItemsIfPending()"), StringComparison.Ordinal);
        Assert.DoesNotContain("SizeChanged += (_, _) => SizeThemeItems", code, StringComparison.Ordinal);
    }

    /// <summary>
    /// SVA-21 PR A: "Dados" and "Sobre" never stay in the old columns after a scale change with the page open. The page
    /// is told the change after the triggers (it subscribes on load, they while the page is built) and re-places the
    /// cards on a later dispatcher turn; a WidthStates move re-places them too.
    /// </summary>
    [Fact]
    public void TheLinkCards_ArePlacedAgain_AfterAScaleChange_AndAfterTheStateMoves()
    {
        var code = AppSourceTree.CodeWithoutComments("Views/SettingsPage.xaml.cs");
        Assert.Contains("public sealed partial class SettingsPage : Page, ISettingsNavigationTarget, ITextScaleListener", code, StringComparison.Ordinal);
        Assert.Contains("WidthStates.CurrentStateChanged += (_, _) => PlaceLinkCards();", code, StringComparison.Ordinal);
        Assert.Contains("void ITextScaleListener.OnTextScaleChanged(double scale) =>\n        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, OnTextScaleApplied);", code.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        var applied = Body(code, "private void OnTextScaleApplied()");
        Assert.True(applied.IndexOf("SizeThemeItems();", StringComparison.Ordinal) is >= 0 and var sized
            && applied.IndexOf("PlaceLinkCards();", StringComparison.Ordinal) > sized, "the cards are placed after the items are sized");
        var constructor = code[code.IndexOf("InitializeComponent();", StringComparison.Ordinal)..code.IndexOf("Loaded += OnLoaded;", StringComparison.Ordinal)];
        Assert.Contains("SystemTextScale.Shared.Subscribe(this);", constructor, StringComparison.Ordinal);
        Assert.Contains("Unloaded += (_, _) => SystemTextScale.Shared.Unsubscribe(this);", constructor, StringComparison.Ordinal);
        Assert.True(
            constructor.IndexOf("Loaded += (_, _) =>", StringComparison.Ordinal) < constructor.IndexOf("SystemTextScale.Shared.Subscribe(this);", StringComparison.Ordinal),
            "the page subscribes when it loads, after the triggers subscribed in InitializeComponent");
    }

    /// <summary>The cards' one column and the Narrow state are the same rule at every width and scale.</summary>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(1.5, 0)]
    [InlineData(2, 0)]
    [InlineData(2.25, 0)]
    [InlineData(double.NaN, 0)]
    [InlineData(1, 3)]
    [InlineData(2, 3)]
    public void TheCardColumns_AndTheNarrowState_AgreeAtEveryWidth(double scale, int contributed)
    {
        for (var width = 300d; width <= 2000; width += 0.5)
        {
            var narrow = SaContentWidthTrigger.Matches(width, 0, 700, scalesWithText: true, scale);
            Assert.Equal(narrow, ServerMonitor.App.Views.SettingsLinkCardLayout.Columns(contributed, width, 0, scale) == 1);
        }
    }

    private static string Body(string code, string signature)
    {
        var start = code.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, signature + " is missing");
        var open = code.IndexOf('{', start);
        var depth = 0;
        for (var i = open; i < code.Length; i++)
        {
            if (code[i] == '{') depth++;
            else if (code[i] == '}' && --depth == 0) return code[open..(i + 1)];
        }

        throw new InvalidOperationException(signature + " has no body.");
    }

    [Fact]
    public void TheSettingsPage_UsesTheLocalStyles_AndMinimumWidths()
    {
        var page = Settings();
        foreach (var shared in new[] { "SaSegmentedThemeTrackStyle", "SaSegmentedThemeItemStyle", "SaSelectorPillStyle", "SaPillButtonXSmallStyle", "SaDisclosureButtonStyle" })
        {
            Assert.DoesNotContain(page.Descendants(), e => A(e, "Style") == "{StaticResource " + shared + "}");
        }

        Assert.Equal(3, page.Descendants().Count(e => A(e, "Style") == "{StaticResource SettingsThemeItemStyle}"));
        Assert.Equal(2, page.Descendants().Count(e => A(e, "Style") == "{StaticResource SettingsDisclosureButtonStyle}"));
        foreach (var (name, min) in new[] { ("LanguageControl", "250"), ("CompactControl", "152") })
        {
            var control = page.Descendants().Single(e => Name(e) == name);
            Assert.Null(A(control, "Width"));
            Assert.Equal(min, A(control, "MinWidth"));
        }
    }

    private static string? SharedSetter(string key, string property)
    {
        foreach (var file in AppSourceTree.Files(".xaml").Where(AppSourceTree.IsUnderStyles))
        {
            var style = AppSourceTree.LoadXaml(file).Descendants().FirstOrDefault(e => e.Name.LocalName == "Style" && Key(e) == key);
            if (style is not null)
            {
                return style.Elements().Where(e => e.Name.LocalName == "Setter").Single(e => A(e, "Property") == property).Attribute("Value")!.Value
                    .ToString(CultureInfo.InvariantCulture);
            }
        }

        throw new InvalidOperationException(key + " is not a shared style.");
    }
}
