using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ServerMonitor.App.Tests.Architecture;

/// <summary>
/// SVA-21 PR B. The shared typography's line height grows with the Windows text scale: every LineHeight the app XAML
/// sets (a style setter or a local value) has its <c>SaTextScale.LineHeight</c> twin with the same token, so no text
/// keeps a fixed BlockLineHeight that squeezes larger text. One listener for the whole app, the texts held weakly.
/// A text in a fixed-height slot of another screen keeps the token (<c>SaTextScale.FixedSlot</c>), exactly as before,
/// until SVA-73 adapts those screens: this pins that list both ways.
/// </summary>
public sealed class SharedTypographyContractTests
{
    private static readonly XNamespace Primitives = "using:ServerMonitor.App.Controls.Primitives";
    private static readonly XName ScaledLineHeight = Primitives + "SaTextScale.LineHeight";
    private static readonly XName FixedSlot = Primitives + "SaTextScale.FixedSlot";

    // Containers that scroll (what grows is reached by scrolling, not cut) end the search for a fixed slot.
    private static readonly HashSet<string> Scrolls = new(StringComparer.Ordinal) { "ScrollViewer", "ListView", "GridView", "ItemsRepeater" };

    // Fixed sizes that never hold text.
    private static readonly HashSet<string> NoText = new(StringComparer.Ordinal) { "ProgressRing", "SaSkeleton", "Rectangle", "Ellipse", "Path", "SaIcon" };

    private static string? A(XElement e, string name) => (string?)e.Attribute(name);

    private static IEnumerable<(string File, XDocument Document)> Xaml() =>
        AppSourceTree.Files(".xaml").Select(file => (file, XDocument.Load(AppSourceTree.Full(file), LoadOptions.SetLineInfo)));

    private static bool IsScaledTwin(XElement setter) =>
        A(setter, "Property") is { } property
        && property.Split(':') is [var prefix, "SaTextScale.LineHeight"]
        && setter.GetNamespaceOfPrefix(prefix) == Primitives;

    [Fact]
    public void EveryLineHeightSetter_HasItsScaledTwin_WithTheSameToken()
    {
        var failures = new List<string>();
        var styles = 0;
        foreach (var (file, document) in Xaml())
        {
            foreach (var style in document.Descendants().Where(e => e.Name.LocalName == "Style"))
            {
                var setters = style.Elements().Where(e => e.Name.LocalName == "Setter").ToList();
                var plain = setters.Where(s => A(s, "Property") == "LineHeight").Select(s => A(s, "Value")).ToList();
                var scaled = setters.Where(IsScaledTwin).Select(s => A(s, "Value")).ToList();
                var twinsByText = setters.Count(s => A(s, "Property")?.EndsWith("SaTextScale.LineHeight", StringComparison.Ordinal) == true);
                if (plain.Count == 0 && twinsByText == 0) continue;
                styles++;
                var name = $"{file}: {(string?)style.Attribute(AppSourceTree.Xaml + "Key") ?? A(style, "TargetType")}";
                if (A(style, "TargetType") != "TextBlock") failures.Add($"{name}: a line height style for {A(style, "TargetType")}, which SaTextScale ignores");
                if (twinsByText != scaled.Count) failures.Add($"{name}: a SaTextScale.LineHeight setter whose prefix is not the primitives namespace");
                if (plain.Count != 1 || scaled.Count != 1 || plain[0] != scaled[0])
                {
                    failures.Add($"{name}: LineHeight [{string.Join(", ", plain)}] and SaTextScale.LineHeight [{string.Join(", ", scaled)}] must be one pair with the same token");
                }
                else if (!plain[0]!.StartsWith("{StaticResource SaLineHeight", StringComparison.Ordinal))
                {
                    failures.Add($"{name}: the line height is a ramp token, not {plain[0]}");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        Assert.Equal(39, styles); // 32 in Typography.xaml, 4 in Sa.Text.xaml, 3 in Sa.Primitives.xaml
    }

    [Fact]
    public void EveryLocalLineHeight_HasItsScaledTwin_WithTheSameValue()
    {
        var pairs = new List<string>();
        var failures = new List<string>();
        foreach (var (file, document) in Xaml())
        {
            foreach (var element in document.Descendants().Where(e => e.Attribute("LineHeight") is not null || e.Attribute(ScaledLineHeight) is not null))
            {
                var plain = A(element, "LineHeight");
                var scaled = (string?)element.Attribute(ScaledLineHeight);
                if (plain is null || plain != scaled) failures.Add($"{file}: <{element.Name.LocalName}> LineHeight '{plain}' vs SaTextScale.LineHeight '{scaled}'");
                else if (element.Name.LocalName is not ("TextBlock" or "ContentPresenter")) failures.Add($"{file}: <{element.Name.LocalName}> is not a TextBlock or ContentPresenter, which SaTextScale ignores");
                else pairs.Add($"{file}={plain}");
            }

            // No twin under another prefix that would not resolve to the primitives namespace.
            failures.AddRange(document.Descendants().Attributes()
                .Where(a => a.Name.LocalName == "SaTextScale.LineHeight" && a.Name != ScaledLineHeight)
                .Select(a => $"{file}: {a.Name} is not the primitives namespace"));
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        Assert.Equal(
            [
                "Qa/Gallery/QaTypographyPage.xaml=40",
                "Styles/Components/Sa.Dialogs.xaml={StaticResource SaLineHeightEmptyTitle}",
                "Views/DashboardPage.xaml={StaticResource SaLineHeightPageTitle}",
            ],
            pairs.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EveryStyledTextInAFixedHeightSlot_KeepsTheToken_AndOnlyThose()
    {
        var expected = new Dictionary<string, int>(StringComparer.Ordinal);
        var failures = new List<string>();
        foreach (var (file, document) in Xaml().Where(x => !x.File.StartsWith("Qa/", StringComparison.Ordinal)))
        {
            foreach (var text in document.Descendants().Where(e => e.Name.LocalName == "TextBlock"))
            {
                var inSlot = text.Attribute("Style") is not null && FixedSlotAncestor(text) is not null;
                var marked = (string?)text.Attribute(FixedSlot);
                if (inSlot) expected[file] = expected.GetValueOrDefault(file) + 1;
                if (inSlot && marked != "True") failures.Add($"{file}: a styled TextBlock in a fixed-height slot without SaTextScale.FixedSlot=\"True\" (line {Line(text)})");
                if (!inSlot && marked is not null) failures.Add($"{file}: SaTextScale.FixedSlot outside a fixed-height slot (line {Line(text)})");
            }

            failures.AddRange(document.Descendants().Where(e => e.Name.LocalName != "TextBlock" && e.Attribute(FixedSlot) is not null)
                .Select(e => $"{file}: SaTextScale.FixedSlot on <{e.Name.LocalName}>, which it does not change"));
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        // The SVA-73 list. Shrinks as each screen is adapted (a real fix removes the fixed height, then the opt-out).
        Assert.Equal(
            new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["Controls/CompactShell.xaml"] = 10,
                ["MainWindow.xaml"] = 1,
                ["Styles/Components/Sa.Primitives.xaml"] = 1,
                ["Views/DashboardPage.xaml"] = 1,
                ["Views/ServerDetailPage.xaml"] = 17,
                ["Views/WorkloadsPage.xaml"] = 4,
            },
            expected);
    }

    [Fact]
    public void Settings_HasNoFixedSlot_SoAllItsTextScales()
    {
        var page = AppSourceTree.LoadXaml("Views/SettingsPage.xaml");
        Assert.DoesNotContain(page.Descendants(), e => e.Attribute(FixedSlot) is not null);
        Assert.DoesNotContain(page.Descendants().Where(e => e.Name.LocalName == "TextBlock" && e.Attribute("Style") is not null), t => FixedSlotAncestor(t) is not null);
    }

    [Fact]
    public void TheLineHeight_IsSetByOneListener_OverWeaklyHeldTexts()
    {
        var code = AppSourceTree.CodeWithoutComments("Controls/Primitives/SaTextScale.cs");
        Assert.Contains("public static class SaTextScale", code, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(code, @"new Listener\(\)"));
        Assert.Contains("private sealed class Listener : ITextScaleListener", code, StringComparison.Ordinal);
        Assert.Contains("private static readonly TextScaleTargets<FrameworkElement> Targets = new();", code, StringComparison.Ordinal);
        // The ramp reaches a TextBlock, and the dialog title's ContentPresenter (Sa.Dialogs.xaml).
        Assert.Contains("if (element is not (TextBlock or ContentPresenter)) return;", code, StringComparison.Ordinal);
        Assert.Contains("presenter.LineHeight = ScaledLineHeight.For(token, scale, !GetFixedSlot(presenter));", code, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(code, @"\.Subscribe\("));
        Assert.Contains("if (_listener is null)", code[..code.IndexOf(".Subscribe(", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.Contains("source.Subscribe(_listener);", code, StringComparison.Ordinal);
        Assert.DoesNotContain("+=", code, StringComparison.Ordinal);
        Assert.DoesNotContain("Unsubscribe", code, StringComparison.Ordinal);
        Assert.DoesNotContain("UISettings", code, StringComparison.Ordinal);
        Assert.Contains("foreach (var text in Targets.Snapshot())", code, StringComparison.Ordinal);
        Assert.Contains("block.LineHeight = ScaledLineHeight.For(token, scale, block.IsTextScaleFactorEnabled && !GetFixedSlot(block));", code, StringComparison.Ordinal);
        Assert.Contains("Apply(text, source.Scale);", code, StringComparison.Ordinal);
        Assert.Contains("new PropertyMetadata(double.NaN, OnChanged)", code, StringComparison.Ordinal);
        Assert.Contains("new PropertyMetadata(false, OnChanged)", code, StringComparison.Ordinal);
        // A style swap to one without a token drops only the value this set.
        Assert.Contains("text.ClearValue(text is TextBlock ? TextBlock.LineHeightProperty : ContentPresenter.LineHeightProperty);", code, StringComparison.Ordinal);

        var targets = AppSourceTree.CodeWithoutComments("Services/ScaledLineHeight.cs");
        Assert.Contains("ConditionalWeakTable<T, object>", targets, StringComparison.Ordinal);
        Assert.Contains("scalesWithText ? token * TextScaleSource.Normalize(scale) : token", targets, StringComparison.Ordinal);
    }

    private static XElement? FixedSlotAncestor(XElement text)
    {
        foreach (var ancestor in text.Ancestors())
        {
            var name = ancestor.Name.LocalName;
            if (Scrolls.Contains(name)) return null;
            if (!NoText.Contains(name) && A(ancestor, "Height") is { } height
                && double.TryParse(height, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value))
            {
                return ancestor;
            }
        }

        return null;
    }

    private static int Line(XElement element) => ((System.Xml.IXmlLineInfo)element).LineNumber;
}
