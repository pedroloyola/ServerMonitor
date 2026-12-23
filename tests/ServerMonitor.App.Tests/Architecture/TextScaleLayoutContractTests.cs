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
    public void TheThemeItems_KeepTheSharedFixedWidth_SoDraggingStaysStable()
    {
        // The theme track allows dragging: its items must not follow the predicted label's weight (Ui111 C-1).
        var style = Settings().Descendants().Single(e => e.Name.LocalName == "Style" && Key(e) == "SettingsThemeItemStyle");
        var properties = style.Elements().Where(e => e.Name.LocalName == "Setter").Select(e => A(e, "Property")).ToList();
        Assert.DoesNotContain("Width", properties);
        Assert.DoesNotContain("MinWidth", properties);
        Assert.Equal("88", SharedSetter("SaSegmentedThemeItemStyle", "Width"));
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
