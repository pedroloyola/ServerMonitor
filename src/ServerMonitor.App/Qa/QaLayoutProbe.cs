using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using ServerMonitor.App.Services;
using ServerMonitor.App.Views;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI.ViewManagement;

namespace ServerMonitor.App.Qa;

/// <summary>
/// QA-ONLY (SVA-21 PR 0, spike). The WinUI half of <c>--qa-layout-probe</c>: once the overview harness shows Settings,
/// it resizes the window to a Narrow and a Wide width, measures every visible TextBlock of the page, writes
/// <see cref="QaLayoutProbePolicy.ReportFileName"/> into the launch's per-process QA folder and exits (0 with a report,
/// 3 on a harness error). It reads the layout only: no setting, no file outside the QA folder, no network.
/// The report carries element paths and sizes, never text content. Excluded from Release (see ServerMonitor.App.csproj).
/// </summary>
internal static class QaLayoutProbe
{
    public const int HarnessErrorExitCode = 3;

    // Window widths in DIPs: Narrow puts the page's content under SettingsPage's 700 breakpoint, Wide well above it. The
    // report records the VisualState each width actually reached, so a wrong guess shows instead of passing silently.
    private static readonly (string Name, int Dips)[] Widths = [("narrow", 640), ("wide", 1280)];
    private const int HeightDips = 900;

    public static bool IsRequested() => QaLayoutProbePolicy.IsRequested(Environment.GetCommandLineArgs(), isDebugBuild: true);

    public static async Task RunAndExitAsync(Window window)
    {
        var exitCode = HarnessErrorExitCode;
        var language = QaUiLanguageComposition.RequestedLanguage() ?? "default";
        var scale = new UISettings().TextScaleFactor;
        QaLayoutProbeReport report;
        try
        {
            var captures = new List<QaLayoutCapture>();
            foreach (var (name, dips) in Widths)
            {
                captures.Add(await CaptureAsync(window, name, dips));
            }

            report = new(QaLayoutProbeReport.SchemaId, Now(), language, scale, captures, QaLayoutProbeAnalysis.Analyze(captures), null);
            exitCode = 0;
        }
        catch (Exception exception)
        {
            report = new(QaLayoutProbeReport.SchemaId, Now(), language, scale, [], [], exception.ToString());
        }

        try
        {
            Write(report);
        }
        catch
        {
            exitCode = HarnessErrorExitCode; // The exit code alone still reports the harness error.
        }

        Environment.Exit(exitCode);
    }

    private static async Task<QaLayoutCapture> CaptureAsync(Window window, string name, int dips)
    {
        var root = window.Content as FrameworkElement ?? throw new InvalidOperationException("The window has no content.");
        var rasterization = root.XamlRoot?.RasterizationScale ?? 1.0;
        window.AppWindow.Resize(new SizeInt32((int)Math.Round(dips * rasterization), (int)Math.Round(HeightDips * rasterization)));
        var page = await SettledSettingsPageAsync(root);
        var state = page.Content is FrameworkElement content
            ? VisualStateManager.GetVisualStateGroups(content).FirstOrDefault(g => g.Name == "WidthStates")?.CurrentState?.Name
            : null;
        var texts = Measure(page);
        var (visibleLeft, visibleWidth) = VisibleArea(page);
        return new(name, dips, state, texts, visibleLeft, visibleWidth);
    }

    // Two settle rounds after the page is loaded: the resize, then the VisualState setters it triggers.
    private static async Task<SettingsPage> SettledSettingsPageAsync(FrameworkElement root)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            await Task.Delay(100);
            root.UpdateLayout();
            if (Find<SettingsPage>(root) is { IsLoaded: true } page)
            {
                await Task.Delay(300);
                root.UpdateLayout();
                await Task.Delay(300);
                root.UpdateLayout();
                return page;
            }
        }

        throw new TimeoutException("Settings did not load within 10 s.");
    }

    private static List<QaLayoutText> Measure(SettingsPage page)
    {
        var host = new Canvas { Opacity = 0, IsHitTestVisible = false };
        var popup = new Popup { XamlRoot = page.XamlRoot, Child = host, IsHitTestVisible = false, HorizontalOffset = -100000 };
        popup.IsOpen = true;
        try
        {
            var result = new List<QaLayoutText>();
            foreach (var (text, path) in Texts(page, "SettingsPage"))
            {
                if (text.ActualWidth <= 0 || text.ActualHeight <= 0 || !IsShown(text, page)) continue;
                var origin = text.TransformToVisual(page).TransformPoint(new Point(0, 0));
                var (clip, clipPath) = ClippingAncestor(text, page, path);
                var clipOrigin = clip?.TransformToVisual(page).TransformPoint(new Point(0, 0));
                result.Add(new(
                    path, origin.X, origin.Y, text.ActualWidth, text.ActualHeight,
                    RequiredHeight(host, text, QaLayoutProbeAnalysis.MeasureWidth(text.ActualWidth)),
                    RequiredHeight(host, text, text.ActualWidth), text.FontSize, NaturalLineHeight(host, text),
                    text.LineHeight, text.MaxLines, text.IsTextTrimmed,
                    text.TextWrapping == TextWrapping.NoWrap ? RequiredWidth(host, text) : double.NaN,
                    clipOrigin?.X ?? double.NaN, clipOrigin?.Y ?? double.NaN,
                    clip?.ActualWidth ?? double.NaN, clip?.ActualHeight ?? double.NaN, clipPath));
            }

            return result;
        }
        finally
        {
            popup.IsOpen = false;
            popup.Child = null;
        }
    }

    // SVA-21 PR B: the part of the page the person sees across, in the texts' coordinates: the viewport of the page's
    // scroller (horizontal scrolling is off, so nothing past it can be reached), else the page itself.
    private static (double Left, double Width) VisibleArea(SettingsPage page)
    {
        if (page.Content is ScrollViewer { ViewportWidth: > 0 } scroller)
        {
            var origin = scroller.TransformToVisual(page).TransformPoint(new Point(0, 0));
            return (origin.X, scroller.ViewportWidth);
        }

        return (0, page.ActualWidth);
    }

    // A live clone (inside the popup, so the system text scale applies to it) without MaxHeight or a parent's limit.
    private static double RequiredHeight(Canvas host, TextBlock text, double width)
    {
        var clone = Clone(text, text.LineHeight);
        return MeasureIn(host, clone, width);
    }

    // The one-line width of a text that does not wrap, from a live clone with no width limit.
    private static double RequiredWidth(Canvas host, TextBlock text)
    {
        var clone = Clone(text, text.LineHeight);
        host.Children.Add(clone);
        try
        {
            clone.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return clone.DesiredSize.Width;
        }
        finally
        {
            host.Children.Remove(clone);
        }
    }

    // SVA-21 PR A: the nearest ancestor below the page that cuts what sticks out of it: one with a fixed size (Width,
    // Height, MaxWidth or MaxHeight set) or a Clip. A scroller ends the search: what it holds scrolls, it is not cut.
    // The path is the ancestor's prefix of the text's own path (element names only, no text).
    private static (FrameworkElement? Element, string? Path) ClippingAncestor(TextBlock text, UIElement page, string textPath)
    {
        var depth = 0;
        for (var current = VisualTreeHelper.GetParent(text); current is not null && !ReferenceEquals(current, page); current = VisualTreeHelper.GetParent(current))
        {
            depth++;
            if (current is ScrollViewer or ScrollContentPresenter) return (null, null);
            if (current is FrameworkElement element && (IsFixed(element) || element.Clip is not null))
            {
                return (element, AncestorPath(textPath, depth));
            }
        }

        return (null, null);
    }

    private static bool IsFixed(FrameworkElement element) =>
        double.IsFinite(element.Width) || double.IsFinite(element.Height)
        || double.IsFinite(element.MaxWidth) || double.IsFinite(element.MaxHeight);

    private static string AncestorPath(string textPath, int depth)
    {
        var end = textPath.Length;
        for (var i = 0; i < depth && end > 0; i++) end = textPath.LastIndexOf('/', end - 1);
        return end > 0 ? textPath[..end] : textPath;
    }

    private static double NaturalLineHeight(Canvas host, TextBlock text)
    {
        var clone = Clone(text, 0);
        clone.Text = "Mg";
        clone.TextWrapping = TextWrapping.NoWrap;
        return MeasureIn(host, clone, double.PositiveInfinity);
    }

    private static double MeasureIn(Canvas host, TextBlock clone, double width)
    {
        host.Children.Add(clone);
        try
        {
            clone.Measure(new Size(width, double.PositiveInfinity));
            return clone.DesiredSize.Height;
        }
        finally
        {
            host.Children.Remove(clone);
        }
    }

    private static TextBlock Clone(TextBlock text, double lineHeight) => new()
    {
        Text = text.Text,
        FontFamily = text.FontFamily,
        FontSize = text.FontSize,
        FontWeight = text.FontWeight,
        FontStyle = text.FontStyle,
        FontStretch = text.FontStretch,
        CharacterSpacing = text.CharacterSpacing,
        TextWrapping = text.TextWrapping,
        LineHeight = lineHeight,
        LineStackingStrategy = text.LineStackingStrategy,
        TextLineBounds = text.TextLineBounds,
        OpticalMarginAlignment = text.OpticalMarginAlignment,
        Padding = text.Padding,
        IsTextScaleFactorEnabled = text.IsTextScaleFactorEnabled,
    };

    private static bool IsShown(UIElement element, UIElement page)
    {
        for (DependencyObject? current = element; current is not null && !ReferenceEquals(current, page); current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement { Visibility: Visibility.Collapsed } or UIElement { Opacity: 0 }) return false;
        }

        return true;
    }

    private static IEnumerable<(TextBlock Text, string Path)> Texts(DependencyObject node, string path)
    {
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            var childPath = $"{path}/{Segment(child, i)}";
            if (child is TextBlock text)
            {
                yield return (text, childPath);
            }

            foreach (var nested in Texts(child, childPath))
            {
                yield return nested;
            }
        }
    }

    // Type, then x:Name or AutomationId when there is one, else the child index: stable across languages, no text.
    private static string Segment(DependencyObject node, int index)
    {
        var id = node is FrameworkElement element
            ? !string.IsNullOrEmpty(element.Name) ? element.Name : AutomationProperties.GetAutomationId(element)
            : null;
        return string.IsNullOrEmpty(id)
            ? $"{node.GetType().Name}[{index.ToString(CultureInfo.InvariantCulture)}]"
            : $"{node.GetType().Name}#{id}";
    }

    private static T? Find<T>(DependencyObject node)
        where T : DependencyObject
    {
        if (node is T match) return match;
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            if (Find<T>(VisualTreeHelper.GetChild(node, i)) is { } found) return found;
        }

        return null;
    }

    private static void Write(QaLayoutProbeReport report)
    {
        var directory = QaStartupIsolation.DefaultRoot();
        if (QaPathSafety.CrossesReparsePoint(directory))
        {
            throw new InvalidOperationException($"Refusing to write the QA report through a reparse point: {directory}");
        }

        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, QaLayoutProbePolicy.ReportFileName),
            JsonSerializer.Serialize(report, QaLayoutProbeReport.JsonOptions));
    }

    private static string Now() => DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
}
