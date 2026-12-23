using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ServerMonitor.App.Qa;

/// <summary>One text element as the probe measured it, in DIPs relative to the window content.</summary>
/// <param name="Path">Type chain from the page down, with x:Name / AutomationId where one exists (no text content).</param>
/// <param name="RequiredHeight">Height the same text needs with no height limit, at
/// <see cref="QaLayoutProbeAnalysis.MeasureWidth"/> of <paramref name="Width"/>.</param>
/// <param name="RequiredHeightAtTightWidth">The same at exactly <paramref name="Width"/>. Not judged: kept in the report
/// to show how many texts wrap only because of rounding (SVA-21 PR 0, the first hosted run).</param>
/// <param name="NaturalLineHeight">Height of one line of the same font with no fixed LineHeight, measured live (so it
/// carries the system text scale, which WinUI applies non-linearly).</param>
/// <param name="RequiredWidth">The width the text needs on one line when it does not wrap (NaN for a wrapping text, whose
/// width is the room it was given).</param>
/// <param name="ClipX">Bounds of the nearest ancestor that clips the text or has a fixed size (Width, Height, MaxWidth,
/// MaxHeight or a Clip), in the same coordinates; NaN when there is none below the page or its scroller.</param>
public sealed record QaLayoutText(
    string Path,
    double X,
    double Y,
    double Width,
    double Height,
    double RequiredHeight,
    double RequiredHeightAtTightWidth,
    double FontSize,
    double NaturalLineHeight,
    double LineHeight,
    int MaxLines,
    bool IsTextTrimmed,
    double RequiredWidth = double.NaN,
    double ClipX = double.NaN,
    double ClipY = double.NaN,
    double ClipWidth = double.NaN,
    double ClipHeight = double.NaN,
    string? ClipPath = null);

/// <summary>One window width: the page's WidthStates state and every visible text.</summary>
/// <param name="VisibleLeft">SVA-21 PR B. Left edge of the page's visible area (its scroller's viewport), in the texts'
/// coordinates; NaN when the probe could not find it.</param>
/// <param name="VisibleWidth">Width of that area. Horizontal scrolling is off, so whatever ends past it is cut.</param>
public sealed record QaLayoutCapture(
    string Width,
    double WindowWidthDips,
    string? WidthState,
    IReadOnlyList<QaLayoutText> Texts,
    double VisibleLeft = double.NaN,
    double VisibleWidth = double.NaN);

/// <summary>One finding. Kinds: trimmed, clipped-vertically, clipped-by-parent, cramped-line, overlap, past-page.</summary>
public sealed record QaLayoutFinding(string Width, string Kind, string Path, string Detail);

/// <summary>The --qa-layout-probe report (layout-probe.json).</summary>
public sealed record QaLayoutProbeReport(
    string Schema,
    string GeneratedAtUtc,
    string UiLanguage,
    double SystemTextScale,
    IReadOnlyList<QaLayoutCapture> Captures,
    IReadOnlyList<QaLayoutFinding> Findings,
    string? Error)
{
    public const string SchemaId = "serveralyzer.qa.layout-probe/3";

    /// <summary>How the report is written: indented, and a NaN (a text with no clipping ancestor, or one that wraps) is
    /// written as "NaN" instead of failing the whole report.</summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };
}

/// <summary>
/// SVA-21 PR 0. The pure half of the layout probe: what counts as clipped, trimmed, cramped or overlapping, from the
/// numbers the WinUI half measured. No XAML types, so every rule is unit-tested without a window.
/// </summary>
public static class QaLayoutProbeAnalysis
{
    /// <summary>Layout rounding noise: differences at or under this many DIPs are not findings.</summary>
    public const double Tolerance = 1.0;

    /// <summary>A fixed LineHeight under this fraction of the font's natural line leaves the glyphs no room (about one em
    /// for Segoe UI, whose natural line is about 1.33 em).</summary>
    public const double CrampedRatio = 0.75;

    /// <summary>DIPs added to a text's width before its required height is measured.</summary>
    public const double WidthAllowance = 1.0;

    /// <summary>
    /// The width a text's required height is measured at. ActualWidth is the layout-rounded width of a text that hugs its
    /// content, which can sit a fraction of a DIP under the unrounded width the text needs; measured there, the last word
    /// wraps to a second line and the text looks clipped by exactly one line. Rounding up and adding
    /// <see cref="WidthAllowance"/> absorbs that and nothing more: a text that is really cut needs a whole line it does not
    /// have, which one or two DIPs of width never give back.
    /// </summary>
    public static double MeasureWidth(double actualWidth) =>
        actualWidth > 0 ? Math.Ceiling(actualWidth) + WidthAllowance : actualWidth;

    /// <summary>A text that fits at <see cref="MeasureWidth"/> but not at its exact width: rounding, never a finding.</summary>
    public static bool WrapsOnlyAtTightWidth(QaLayoutText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.RequiredHeightAtTightWidth > text.Height + Tolerance && text.RequiredHeight <= text.Height + Tolerance;
    }

    public static IReadOnlyList<QaLayoutFinding> Analyze(IReadOnlyList<QaLayoutCapture> captures)
    {
        ArgumentNullException.ThrowIfNull(captures);
        var findings = new List<QaLayoutFinding>();
        foreach (var capture in captures)
        {
            var texts = capture.Texts.Where(IsMeasurable).ToList();
            foreach (var text in texts)
            {
                if (text.IsTextTrimmed)
                {
                    findings.Add(new(capture.Width, "trimmed", text.Path, $"width {F(text.Width)}"));
                }

                // A MaxLines text is meant to stop growing; its cut is the 'trimmed' finding above, not a clip.
                if (text.MaxLines == 0 && text.RequiredHeight > text.Height + Tolerance)
                {
                    findings.Add(new(capture.Width, "clipped-vertically", text.Path, $"needs {F(text.RequiredHeight)}, has {F(text.Height)}"));
                }

                if (OutsideParent(text) is { } outside)
                {
                    findings.Add(new(capture.Width, "clipped-by-parent", text.Path, $"{outside} of {text.ClipPath}"));
                }

                if (text.LineHeight > 0 && text.LineHeight < text.NaturalLineHeight * CrampedRatio)
                {
                    findings.Add(new(capture.Width, "cramped-line", text.Path, $"line {F(text.LineHeight)}, natural {F(text.NaturalLineHeight)}"));
                }

                if (PastPage(text, capture.VisibleLeft, capture.VisibleWidth) is { } past)
                {
                    findings.Add(new(capture.Width, "past-page", text.Path, $"{past} of the visible width {F(capture.VisibleWidth)}"));
                }
            }

            for (var i = 0; i < texts.Count; i++)
            {
                for (var j = i + 1; j < texts.Count; j++)
                {
                    if (Overlaps(texts[i], texts[j]))
                    {
                        findings.Add(new(capture.Width, "overlap", texts[i].Path, texts[j].Path));
                    }
                }
            }
        }

        return findings;
    }

    /// <summary>
    /// SVA-21 PR A. A text whose box goes outside the nearest ancestor that clips it or has a fixed size (a button, a
    /// selector item) by more than <see cref="Tolerance"/>: what sticks out is cut, even when the text has the height it
    /// needs. The box is the text's own, widened to <see cref="QaLayoutText.RequiredWidth"/> for a text that does not
    /// wrap. Null when it fits or there is no such ancestor; else which sides stick out and by how much.
    /// </summary>
    public static string? OutsideParent(QaLayoutText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!double.IsFinite(text.ClipX) || !double.IsFinite(text.ClipY) || !double.IsFinite(text.ClipWidth) || !double.IsFinite(text.ClipHeight))
        {
            return null;
        }

        var width = double.IsFinite(text.RequiredWidth) ? Math.Max(text.Width, text.RequiredWidth) : text.Width;
        var sides = new List<string>();
        Side(sides, "left", text.ClipX - text.X);
        Side(sides, "top", text.ClipY - text.Y);
        Side(sides, "right", text.X + width - (text.ClipX + text.ClipWidth));
        Side(sides, "bottom", text.Y + text.Height - (text.ClipY + text.ClipHeight));
        return sides.Count == 0 ? null : string.Join(", ", sides);
    }

    /// <summary>
    /// SVA-21 PR B. A text that ends past the page's visible width (or starts before it) by more than
    /// <see cref="Tolerance"/>. <see cref="OutsideParent"/> only compares a text with its nearest fixed ancestor, so a row
    /// that is wider than the page, with every label inside its own item, passed it; the page does not scroll sideways, so
    /// what is past its edge is cut. Same box as <see cref="OutsideParent"/>. Null when it fits or the edge is unknown.
    /// </summary>
    public static string? PastPage(QaLayoutText text, double visibleLeft, double visibleWidth)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!double.IsFinite(visibleLeft) || !double.IsFinite(visibleWidth) || visibleWidth <= 0) return null;
        var width = double.IsFinite(text.RequiredWidth) ? Math.Max(text.Width, text.RequiredWidth) : text.Width;
        var sides = new List<string>();
        Side(sides, "left", visibleLeft - text.X);
        Side(sides, "right", text.X + width - (visibleLeft + visibleWidth));
        return sides.Count == 0 ? null : string.Join(", ", sides);
    }

    private static void Side(List<string> sides, string name, double overflow)
    {
        if (overflow > Tolerance) sides.Add($"{name} +{F(overflow)}");
    }

    /// <summary>Both rectangles share more than <see cref="Tolerance"/> DIPs on each axis.</summary>
    public static bool Overlaps(QaLayoutText a, QaLayoutText b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var x = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
        var y = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
        return x > Tolerance && y > Tolerance;
    }

    private static bool IsMeasurable(QaLayoutText text) =>
        double.IsFinite(text.Width) && double.IsFinite(text.Height) && text.Width > 0 && text.Height > 0;

    private static string F(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);
}
