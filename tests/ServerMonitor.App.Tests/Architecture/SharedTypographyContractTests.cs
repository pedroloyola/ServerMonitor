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
                ["Controls/SaSidebar.xaml"] = 1,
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
        // The texts are walked through their own short weak references, never through the keys of a table: a key is the
        // managed wrapper, which can be collected while the text is on screen, and a finalized one must not be walked.
        Assert.Contains("private readonly HashSet<WeakReference<T>> _targets = [];", targets, StringComparison.Ordinal);
        Assert.Contains("if (!reference.TryGetTarget(out var target) || !seen.Add(target)) return true;", targets, StringComparison.Ordinal);
        Assert.Contains("new HashSet<T>(ReferenceEqualityComparer.Instance)", targets, StringComparison.Ordinal);
        Assert.DoesNotContain("foreach (var pair in", targets, StringComparison.Ordinal);
        Assert.DoesNotContain(".Key", targets, StringComparison.Ordinal);
        Assert.DoesNotContain("trackResurrection", targets, StringComparison.Ordinal);
        Assert.DoesNotContain("WeakTrackResurrection", targets, StringComparison.Ordinal);
        Assert.Contains("scalesWithText ? token * TextScaleSource.Normalize(scale) : token", targets, StringComparison.Ordinal);
    }

    // Keyed styles of the app XAML (key -> style), for a Height or MaxHeight that an ancestor gets from its style.
    private static readonly Lazy<Dictionary<string, XElement>> Styles = new(() =>
    {
        var styles = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var (_, document) in Xaml())
        {
            foreach (var style in document.Descendants().Where(e => e.Name.LocalName == "Style"))
            {
                if ((string?)style.Attribute(AppSourceTree.Xaml + "Key") is { } key) styles.TryAdd(key, style);
            }
        }

        return styles;
    });

    private static readonly Regex StaticResource = new(@"^\{StaticResource\s+(?<key>[^\s}]+)\s*\}$", RegexOptions.CultureInvariant);

    private static bool IsFixed(string? size) =>
        size is not null && double.TryParse(size, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value);

    // A style the element names: its own document first, then the app XAML.
    private static XElement? FindStyle(XElement element, string key) =>
        element.Document?.Descendants().FirstOrDefault(e => e.Name.LocalName == "Style" && (string?)e.Attribute(AppSourceTree.Xaml + "Key") == key)
        ?? Styles.Value.GetValueOrDefault(key);

    // A literal Height or MaxHeight, or one from the element's keyed style, following BasedOn (cycles end the walk).
    private static bool HasFixedHeight(XElement element)
    {
        if (IsFixed(A(element, "Height")) || IsFixed(A(element, "MaxHeight"))) return true;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var reference = A(element, "Style");
        while (reference is not null && StaticResource.Match(reference) is { Success: true } match
               && seen.Add(match.Groups["key"].Value) && FindStyle(element, match.Groups["key"].Value) is { } style)
        {
            if (style.Elements().Where(e => e.Name.LocalName == "Setter")
                .Any(s => A(s, "Property") is "Height" or "MaxHeight" && IsFixed(A(s, "Value")))) return true;
            reference = A(style, "BasedOn");
        }

        return false;
    }

    // The element sits in a Grid row (Grid.Row, default 0; every row Grid.RowSpan covers) whose height is a number.
    private static bool InFixedGridRow(XElement element)
    {
        if (element.Parent is not { } grid || grid.Name.LocalName != "Grid") return false;
        var rows = grid.Elements().Where(e => e.Name.LocalName == "Grid.RowDefinitions")
            .SelectMany(d => d.Elements().Where(r => r.Name.LocalName == "RowDefinition")).ToList();
        if (rows.Count == 0) return false;
        var row = int.TryParse(A(element, "Grid.Row"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) ? r : 0;
        var span = int.TryParse(A(element, "Grid.RowSpan"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 1 ? n : 1;
        row = Math.Clamp(row, 0, rows.Count - 1);
        var covered = rows.Skip(row).Take(span).ToList();
        return covered.All(d => IsFixed(A(d, "Height") ?? "*") || IsFixed(A(d, "MaxHeight")));
    }

    private static XElement? FixedSlotAncestor(XElement text)
    {
        if (InFixedGridRow(text)) return text.Parent;
        foreach (var ancestor in text.Ancestors())
        {
            var name = ancestor.Name.LocalName;
            if (Scrolls.Contains(name)) return null;
            if (name.Contains('.')) continue; // a property element (Button.Content), not a container
            if (!NoText.Contains(name) && HasFixedHeight(ancestor)) return ancestor;
            if (InFixedGridRow(ancestor)) return ancestor.Parent;
        }

        return null;
    }

    [Theory]
    [InlineData("<Grid><Grid.RowDefinitions><RowDefinition Height=\"44\"/></Grid.RowDefinitions><StackPanel><TextBlock Style=\"{StaticResource T}\"/></StackPanel></Grid>", true)]
    [InlineData("<Grid><Grid.RowDefinitions><RowDefinition Height=\"*\"/><RowDefinition Height=\"40\"/></Grid.RowDefinitions><TextBlock Grid.Row=\"1\" Style=\"{StaticResource T}\"/></Grid>", true)]
    [InlineData("<Grid><Grid.RowDefinitions><RowDefinition Height=\"40\"/><RowDefinition Height=\"*\"/></Grid.RowDefinitions><TextBlock Grid.Row=\"1\" Style=\"{StaticResource T}\"/></Grid>", false)]
    [InlineData("<Grid><Grid.RowDefinitions><RowDefinition Height=\"40\"/><RowDefinition Height=\"Auto\"/></Grid.RowDefinitions><TextBlock Grid.RowSpan=\"2\" Style=\"{StaticResource T}\"/></Grid>", false)]
    [InlineData("<Grid><Grid.RowDefinitions><RowDefinition Height=\"40\"/><RowDefinition Height=\"20\"/></Grid.RowDefinitions><TextBlock Grid.RowSpan=\"2\" Style=\"{StaticResource T}\"/></Grid>", true)]
    [InlineData("<Grid><Grid.RowDefinitions><RowDefinition Height=\"Auto\" MaxHeight=\"30\"/></Grid.RowDefinitions><TextBlock Style=\"{StaticResource T}\"/></Grid>", true)]
    [InlineData("<Grid><TextBlock Style=\"{StaticResource T}\"/></Grid>", false)]
    [InlineData("<Grid><Grid.RowDefinitions><RowDefinition Height=\"44\"/></Grid.RowDefinitions><Grid.Resources><DataTemplate x:Key=\"D\"><StackPanel><TextBlock Style=\"{StaticResource T}\"/></StackPanel></DataTemplate></Grid.Resources></Grid>", false)]
    [InlineData("<Border MaxHeight=\"30\"><TextBlock Style=\"{StaticResource T}\"/></Border>", true)]
    [InlineData("<Border Style=\"{StaticResource Leaf}\"><TextBlock Style=\"{StaticResource T}\"/></Border>", true)]
    [InlineData("<Border Style=\"{StaticResource Loose}\"><TextBlock Style=\"{StaticResource T}\"/></Border>", false)]
    [InlineData("<Grid><Grid.RowDefinitions><RowDefinition Height=\"44\"/></Grid.RowDefinitions><ScrollViewer><TextBlock Style=\"{StaticResource T}\"/></ScrollViewer></Grid>", false)]
    public void TheFixedSlotSearch_SeesRowsStylesAndMaxHeight(string body, bool fixedSlot)
    {
        var document = XDocument.Parse(
            "<Page xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">"
            + "<Page.Resources><Style x:Key=\"Base\" TargetType=\"Border\"><Setter Property=\"MaxHeight\" Value=\"30\"/></Style>"
            + "<Style x:Key=\"Leaf\" TargetType=\"Border\" BasedOn=\"{StaticResource Base}\"><Setter Property=\"Padding\" Value=\"4\"/></Style>"
            + "<Style x:Key=\"Loose\" TargetType=\"Border\" BasedOn=\"{StaticResource Loose}\"><Setter Property=\"Height\" Value=\"Auto\"/></Style></Page.Resources>"
            + body + "</Page>");
        var text = document.Descendants().Single(e => e.Name.LocalName == "TextBlock");
        Assert.Equal(fixedSlot, FixedSlotAncestor(text) is not null);
    }

    private static int Line(XElement element) => ((System.Xml.IXmlLineInfo)element).LineNumber;
}
