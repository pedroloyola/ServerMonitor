using System.Globalization;

namespace ServerMonitor.App.Qa;

/// <summary>One text element as the probe measured it, in DIPs relative to the window content.</summary>
/// <param name="Path">Type chain from the page down, with x:Name / AutomationId where one exists (no text content).</param>
/// <param name="RequiredHeight">Height the same text needs at <paramref name="Width"/> with no height limit.</param>
/// <param name="NaturalLineHeight">Height of one line of the same font with no fixed LineHeight, measured live (so it
/// carries the system text scale, which WinUI applies non-linearly).</param>
public sealed record QaLayoutText(
    string Path,
    double X,
    double Y,
    double Width,
    double Height,
    double RequiredHeight,
    double FontSize,
    double NaturalLineHeight,
    double LineHeight,
    int MaxLines,
    bool IsTextTrimmed);

/// <summary>One window width: the page's WidthStates state and every visible text.</summary>
public sealed record QaLayoutCapture(string Width, double WindowWidthDips, string? WidthState, IReadOnlyList<QaLayoutText> Texts);

/// <summary>One finding. Kinds: trimmed, clipped-vertically, cramped-line, overlap.</summary>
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
    public const string SchemaId = "serveralyzer.qa.layout-probe/1";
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

                if (text.LineHeight > 0 && text.LineHeight < text.NaturalLineHeight * CrampedRatio)
                {
                    findings.Add(new(capture.Width, "cramped-line", text.Path, $"line {F(text.LineHeight)}, natural {F(text.NaturalLineHeight)}"));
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
