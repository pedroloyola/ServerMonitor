using System.Xml.Linq;
using ServerMonitor.App.Controls.Primitives;
using ServerMonitor.App.Tests.Architecture;
using ServerMonitor.App.Views;

namespace ServerMonitor.App.Tests.Views;

/// <summary>
/// SVA-40 (Figma 368:474): the About card's "Licenças de terceiros" button, left of "Ver no GitHub" and never clipped,
/// and its dialog - the SaDialogStyle shell, a heading title, a keyboard-reachable notices area, only "Fechar" - with
/// its texts in the three languages.
/// </summary>
public sealed class ThirdPartyLicensesAboutTests
{
    private const string Page = "Views/SettingsDataPage.xaml";
    private const string Dialog = "Views/ThirdPartyLicensesDialog.xaml";
    private static readonly string[] Cultures = ["pt-PT", "pt-BR", "en-US"];

    private static readonly LayoutSize Title = new(170, 24);
    private static readonly LayoutSize Pill = new(180, 36);

    private static CardHeaderArrangement Arrange(double width, bool forceBelow = false, LayoutSize? title = null, params LayoutSize[] actions) =>
        CardHeaderLayout.Arrange(
            width, title ?? Title, w => new LayoutSize(Math.Min((title ?? Title).Width, w), (title ?? Title).Width > w ? 48 : 24),
            actions.Length == 0 ? [Pill, Pill] : actions, columnGap: 16, actionSpacing: 12, rowSpacing: 8, minHeight: 36, forceBelow);

    [Fact]
    public void WideEnough_TheTwoButtonsSitRightOfTheTitle_LicencesFirst_12Apart()
    {
        var layout = Arrange(700);

        Assert.False(layout.ActionsBelow);
        Assert.Equal(new LayoutSlot(328, 0, 180, 36), layout.Actions[0]);
        Assert.Equal(new LayoutSlot(520, 0, 180, 36), layout.Actions[1]);
        Assert.Equal(new LayoutSize(700, 36), layout.Size);
        Assert.Equal(312, layout.Title.Width);
    }

    [Fact]
    public void AtTheExactFit_TheyStillShareTheRow()
    {
        Assert.False(Arrange(170 + 16 + 180 + 12 + 180).ActionsBelow);
        Assert.True(Arrange(170 + 16 + 180 + 12 + 180 - 1).ActionsBelow);
    }

    [Fact]
    public void TheNarrowState_PutsThemUnderTheTitle_SideBySide_LeftAligned()
    {
        var layout = Arrange(700, forceBelow: true);

        Assert.True(layout.ActionsBelow);
        Assert.Equal(new LayoutSlot(0, 32, 180, 36), layout.Actions[0]);
        Assert.Equal(new LayoutSlot(192, 32, 180, 36), layout.Actions[1]);
        Assert.Equal(68, layout.Size.Height);
    }

    [Fact]
    public void TooNarrowForBoth_TheyStack_AndNothingPassesTheWidth()
    {
        var layout = Arrange(300);

        Assert.True(layout.ActionsBelow);
        Assert.Equal(new LayoutSlot(0, 32, 180, 36), layout.Actions[0]);
        Assert.Equal(new LayoutSlot(0, 76, 180, 36), layout.Actions[1]);
        Assert.Equal(112, layout.Size.Height);
        Assert.All(layout.Actions, slot => Assert.True(slot.X + slot.Width <= 300));
    }

    [Fact]
    public void WithLargeText_AButtonWiderThanTheCard_GetsTheWholeWidth_NeverClipped()
    {
        var big = new LayoutSize(320, 54);
        var layout = Arrange(240, false, new LayoutSize(300, 40), big, big);

        Assert.True(layout.ActionsBelow);
        Assert.Equal(240, layout.Title.Width);
        Assert.Equal(48, layout.Title.Height);
        Assert.Equal(new LayoutSlot(0, 56, 240, 54), layout.Actions[0]);
        Assert.Equal(new LayoutSlot(0, 118, 240, 54), layout.Actions[1]);
        Assert.Equal(172, layout.Size.Height);
    }

    [Theory]
    [InlineData(1200, 1.0, 324)]
    [InlineData(560, 1.0, 311)]
    [InlineData(500, 1.0, 251)]
    [InlineData(500, 2.0, 138)]
    [InlineData(300, 1.0, 120)]
    [InlineData(double.NaN, 1.0, 324)]
    [InlineData(0, 1.0, 324)]
    [InlineData(500, 0.5, 251)]
    public void TheNoticesArea_Is324_AndShrinksWhenTheWindowIsShort(double rootHeight, double textScale, double expected) =>
        Assert.Equal(expected, ThirdPartyLicensesLayout.NoticesAreaHeight(rootHeight, textScale));

    [Fact]
    public void TheAboutHeader_HasLicencesLeftOfGitHub_SameStyleAndWidth()
    {
        var header = Named(AppSourceTree.LoadXaml(Page), "AboutHeader");
        Assert.Equal("SaCardHeaderPanel", header.Name.LocalName);

        var children = header.Elements().ToList();
        Assert.Equal("SettingsAboutTitle", Uid(children[0]));
        Assert.Equal("Level2", (string?)children[0].Attribute("AutomationProperties.HeadingLevel"));
        Assert.Equal(new[] { "ThirdPartyLicensesButton", "GitHubButton" }, children.Skip(1).Select(e => (string?)e.Attribute(AppSourceTree.Xaml + "Name")));
        foreach (var button in children.Skip(1))
        {
            Assert.Equal("Button", button.Name.LocalName);
            Assert.Equal("180", (string?)button.Attribute("MinWidth"));
            Assert.Equal("{StaticResource SaPillButtonSmallStyle}", (string?)button.Attribute("Style"));
            Assert.Null(button.Attribute("Width"));
        }

        Assert.Equal("{StaticResource SaSpace12}", (string?)header.Attribute("Spacing"));
    }

    [Fact]
    public void TheNarrowState_ForcesTheAboutActionsBelow()
    {
        var setters = AppSourceTree.LoadXaml(Page).Descendants().Where(e => e.Name.LocalName == "Setter")
            .Select(e => (string?)e.Attribute("Target")).ToList();

        Assert.Contains("AboutHeader.ForceBelow", setters);
        Assert.DoesNotContain(setters, t => t is not null && (t.StartsWith("GitHubButton.", StringComparison.Ordinal) || t.StartsWith("ThirdPartyLicensesButton.", StringComparison.Ordinal)));
    }

    [Fact]
    public void ThePage_OpensTheDialog_ReturnsFocus_AndStillFocusesGitHubForAbout()
    {
        var code = AppSourceTree.CodeWithoutComments("Views/SettingsDataPage.xaml.cs");

        Assert.Contains("_thirdPartyLicenses.ShowAsync()", code, StringComparison.Ordinal);
        Assert.True(code.IndexOf("_thirdPartyLicenses.ShowAsync()", StringComparison.Ordinal) < code.IndexOf("ThirdPartyLicensesButton.Focus(", StringComparison.Ordinal));
        Assert.True(code.IndexOf("AboutSection.StartBringIntoView()", StringComparison.Ordinal) < code.IndexOf("GitHubButton.Focus(", StringComparison.Ordinal));
    }

    [Fact]
    public void TheDialog_IsTheSaShell_WithAHeadingTitle_AScrollableArea_AndOnlyClose()
    {
        var document = AppSourceTree.LoadXaml(Dialog);
        var root = document.Root!;

        Assert.Equal("ContentDialog", root.Name.LocalName);
        Assert.Equal("SaDialogStyle", (string?)root.Descendants().Single(e => e.Name.LocalName == "ContentDialog.Style").Elements().Single().Attribute("ResourceKey"));
        Assert.Equal("ThirdPartyLicensesDialog", Uid(root));
        Assert.Equal("Close", (string?)root.Attribute("DefaultButton"));
        Assert.Null(root.Attribute("PrimaryButtonText"));
        Assert.Null(root.Attribute("SecondaryButtonText"));

        var title = root.Descendants().Single(e => e.Name.LocalName == "ContentDialog.Title").Elements().Single();
        Assert.Equal("ThirdPartyLicensesTitle", Uid(title));
        Assert.Equal("Level1", (string?)title.Attribute("AutomationProperties.HeadingLevel"));

        var scroll = Named(document, "NoticesScroll");
        Assert.Equal("ScrollViewer", scroll.Name.LocalName);
        Assert.Equal("True", (string?)scroll.Attribute("IsTabStop"));
        Assert.Equal("Disabled", (string?)scroll.Attribute("HorizontalScrollBarVisibility"));
        Assert.Equal("ThirdPartyLicensesNotices", Uid(scroll));
        Assert.Equal("324", (string?)Named(document, "NoticesSurface").Attribute("Height"));
        Assert.Equal("{StaticResource SaInsetTintedScrollSurfaceStyle}", (string?)Named(document, "NoticesSurface").Attribute("Style"));

        Assert.All(root.Descendants().Where(e => e.Name.LocalName == "Setter" && (string?)e.Attribute("Property") == "IsTextSelectionEnabled"),
            setter => Assert.Equal("True", (string?)setter.Attribute("Value")));
        Assert.DoesNotContain(root.Descendants(), e => e.Name.LocalName is "HyperlinkButton" or "Hyperlink");
    }

    [Fact]
    public void TheDialog_ReadsTheFile_AndLogsOnlyExceptionTypes()
    {
        var code = AppSourceTree.CodeWithoutComments("Views/ThirdPartyLicensesDialog.xaml.cs")
            + AppSourceTree.CodeWithoutComments("Services/ThirdPartyLicensesDialogService.cs");

        Assert.Contains("_reader.ReadAsync()", code, StringComparison.Ordinal);
        Assert.DoesNotContain("Hyperlink", code, StringComparison.Ordinal);
        Assert.DoesNotContain("Launcher", code, StringComparison.Ordinal);
        Assert.DoesNotContain("exception.Message", code, StringComparison.Ordinal);
        Assert.DoesNotContain(", exception)", code, StringComparison.Ordinal);
        Assert.Equal(3, code.Split("exception.GetType().Name").Length - 1);
    }

    [Fact]
    public void TheDialog_DrawsEveryFile_AndSaysWhenOneCouldNotBeRead()
    {
        var code = AppSourceTree.CodeWithoutComments("Views/ThirdPartyLicensesDialog.xaml.cs");

        Assert.Contains("foreach (var document in notices.Documents)", code, StringComparison.Ordinal);
        Assert.Contains("UnavailableText.Visibility = notices.HasUnreadableFile ? Visibility.Visible : Visibility.Collapsed;", code, StringComparison.Ordinal);
        Assert.Contains("new ThirdPartyNoticesSet([], HasUnreadableFile: true)", code, StringComparison.Ordinal);
        var render = code.IndexOf("private void Render(ThirdPartyNoticesSet notices)", StringComparison.Ordinal);
        var clear = code.IndexOf("RemoveNotices();", render, StringComparison.Ordinal);
        var unavailable = code.IndexOf("UnavailableText.Visibility = notices.HasUnreadableFile", render, StringComparison.Ordinal);
        var files = code.IndexOf("foreach (var document in notices.Documents)", render, StringComparison.Ordinal);
        Assert.True(render > 0 && render < clear && clear < unavailable && unavailable < files,
            "the old notices are removed, then the unavailable line is set, then every file is drawn");
    }

    [Fact]
    public void EveryNewText_IsInTheThreeLanguages_AndMatchesTheBrief()
    {
        var keys = NewKeys();
        var cultures = Cultures.ToDictionary(c => c, Resw);
        foreach (var (culture, values) in cultures)
        {
            Assert.All(keys, key => Assert.False(string.IsNullOrWhiteSpace(values.GetValueOrDefault(key)), $"{culture} misses {key}"));
        }

        var pt = cultures["pt-PT"];
        Assert.Equal("Licenças de terceiros", pt["SettingsAboutThirdPartyLicenses.Content"]);
        Assert.Equal("Licenças de terceiros", pt["ThirdPartyLicensesTitle.Text"]);
        Assert.Equal("Licenças de terceiros", pt["ThirdPartyLicensesDialog.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name"]);
        Assert.Equal("O ServerAlyzer usa este software de terceiros. Os avisos aparecem no idioma original.", pt["ThirdPartyLicensesIntro.Text"]);
        Assert.Equal("Fechar", pt["ThirdPartyLicensesDialog.CloseButtonText"]);
        Assert.Equal("Third-party licenses", cultures["en-US"]["SettingsAboutThirdPartyLicenses.Content"]);
        Assert.Equal("Close", cultures["en-US"]["ThirdPartyLicensesDialog.CloseButtonText"]);
    }

    [Fact]
    public void EveryUidOfTheNewXaml_ResolvesInEveryLanguage()
    {
        var uids = new[] { Page, Dialog }
            .SelectMany(file => AppSourceTree.LoadXaml(file).Descendants())
            .Select(Uid).OfType<string>().Distinct(StringComparer.Ordinal).ToList();

        foreach (var culture in Cultures)
        {
            var keys = Resw(culture).Keys;
            Assert.All(uids, uid => Assert.Contains(keys, k => k.StartsWith(uid + ".", StringComparison.Ordinal)));
        }
    }

    private static List<string> NewKeys() =>
    [
        "SettingsAboutThirdPartyLicenses.Content",
        "ThirdPartyLicensesDialog.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
        "ThirdPartyLicensesDialog.CloseButtonText",
        "ThirdPartyLicensesTitle.Text",
        "ThirdPartyLicensesIntro.Text",
        "ThirdPartyLicensesNotices.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name",
        "ThirdPartyLicensesUnavailable.Text"
    ];

    private static Dictionary<string, string> Resw(string culture) =>
        XDocument.Load(AppSourceTree.Full($"Resources/{culture}/Resources.resw")).Root!.Elements("data")
            .ToDictionary(e => (string)e.Attribute("name")!, e => (string?)e.Element("value") ?? string.Empty, StringComparer.Ordinal);

    private static XElement Named(XDocument document, string name) =>
        document.Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Name") == name);

    private static string? Uid(XElement element) => (string?)element.Attribute(AppSourceTree.Xaml + "Uid");
}
