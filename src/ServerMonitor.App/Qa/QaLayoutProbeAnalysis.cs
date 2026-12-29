using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ServerMonitor.App.Windowing;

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
/// MaxHeight or a Clip), in the same coordinates; NaN when there is none below the page or its scroller. SVA-73: a Canvas
/// with no Clip does not count, since it never cuts what it draws (see <see cref="QaLayoutProbeAnalysis.CuttingAncestor"/>).</param>
/// <param name="BehindModal">SVA-73. The text is in a page made inert by a modal layer drawn over it (an inert
/// SaInertHost): the layer covers it by design, so the two are never compared for overlap.</param>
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
    string? ClipPath = null,
    QaLayoutArea? Area = null,
    bool BehindModal = false);

/// <summary>
/// SVA-73. The part of the screen a text can show in: the screen's own bounds cut by the viewport of every scroller around
/// the text, in the texts' coordinates.
/// </summary>
/// <param name="ScrollsAcross">A scroller around the text moves it sideways, so being past the area's side is not a cut.</param>
/// <param name="ScrollsDown">The same up and down.</param>
/// <param name="ScrollerPath">The nearest scroller around the text (element names only); null when there is none.</param>
/// <param name="ScrollerShows">How tall the nearest scroller that moves the text down shows (see
/// <see cref="QaLayoutProbeAnalysis.ScrollerShows"/>); NaN when the probe did not record it, and then the area's own height
/// is used.</param>
public sealed record QaLayoutArea(
    double X,
    double Y,
    double Width,
    double Height,
    bool ScrollsAcross,
    bool ScrollsDown,
    string? ScrollerPath,
    double ScrollerShows = double.NaN);

/// <summary>SVA-73. One scroller around a text, innermost first: its viewport's top and height, in the texts' coordinates,
/// and whether it moves its content up and down.</summary>
public sealed record QaLayoutScroller(double Top, double ViewportHeight, bool ScrollsDown);

/// <summary>SVA-73. One ancestor of a text, innermost first, as far as cutting it goes.</summary>
/// <param name="IsScroller">A ScrollViewer or its presenter: what it holds scrolls, it is not cut.</param>
/// <param name="IsCanvas">A Canvas, which draws its children wherever they are placed, inside its bounds or not.</param>
/// <param name="HasClip">A Clip geometry is set.</param>
/// <param name="HasFixedSize">Width, Height, MaxWidth or MaxHeight is set.</param>
public sealed record QaLayoutAncestor(bool IsScroller, bool IsCanvas, bool HasClip, bool HasFixedSize);

/// <summary>One screen at one window width: its WidthStates state and every visible text.</summary>
/// <param name="VisibleLeft">SVA-21 PR B. Left edge of the page's visible area (its scroller's viewport), in the texts'
/// coordinates; NaN when the probe could not find it.</param>
/// <param name="VisibleWidth">Width of that area. Horizontal scrolling is off, so whatever ends past it is cut.</param>
/// <param name="ClientWidthDips">SVA-73. The window content's real width when the screen was measured: a window larger than
/// the display is cut down by Windows, so <paramref name="WindowWidthDips"/> is only what was asked for.</param>
/// <param name="ClientHeightDips">The same for the height.</param>
public sealed record QaLayoutCapture(
    string Width,
    double WindowWidthDips,
    string? WidthState,
    IReadOnlyList<QaLayoutText> Texts,
    double VisibleLeft = double.NaN,
    double VisibleWidth = double.NaN,
    string Screen = "",
    double ClientWidthDips = double.NaN,
    double ClientHeightDips = double.NaN);

/// <summary>One finding. Kinds: trimmed, clipped-vertically, clipped-by-parent, cramped-line, overlap, past-page,
/// past-bottom (SVA-73).</summary>
public sealed record QaLayoutFinding(string Width, string Kind, string Path, string Detail, string Screen = "");

/// <summary>
/// SVA-83. A width the probe did not measure on a screen because the screen reaches there the same WidthStates state as at
/// a narrower width it did measure (<see cref="QaLayoutProbeAnalysis.SkipsNarrow"/>).
/// </summary>
/// <param name="WidthState">The state both widths reached.</param>
/// <param name="SameAs">The width that was measured instead ("minimum").</param>
public sealed record QaLayoutSkip(string Screen, string Width, double WindowWidthDips, string WidthState, string SameAs);

/// <summary>The --qa-layout-probe report (layout-probe.json).</summary>
/// <param name="WidthsPerScreen">SVA-83. How many widths each screen of this launch has; with <paramref name="Skipped"/>,
/// the number of captures expected of a screen. 0 when unknown.</param>
/// <param name="Skipped">SVA-83. The widths not measured because they reach the same state as a narrower one.</param>
public sealed record QaLayoutProbeReport(
    string Schema,
    string GeneratedAtUtc,
    string UiLanguage,
    double SystemTextScale,
    IReadOnlyList<QaLayoutCapture> Captures,
    IReadOnlyList<QaLayoutFinding> Findings,
    string? Error,
    int WidthsPerScreen = 0,
    IReadOnlyList<QaLayoutSkip>? Skipped = null)
{
    public const string SchemaId = "serveralyzer.qa.layout-probe/5";

    /// <summary>How the report is written: indented, and a NaN (a text with no clipping ancestor, or one that wraps) is
    /// written as "NaN" instead of failing the whole report.</summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };
}

/// <summary>
/// SVA-73. What the probe records when the app dies of an unhandled exception (layout-probe-crash.json, next to where the
/// report would have gone): the screen and width being measured, and each exception's type, HRESULT and stack frames.
/// Never a message: one can carry interface text.
/// </summary>
public sealed record QaLayoutProbeCrash(
    string Schema,
    string GeneratedAtUtc,
    string Source,
    string? Stage,
    IReadOnlyList<QaLayoutProbeCrashException> Exceptions)
{
    public const string SchemaId = "serveralyzer.qa.layout-probe-crash/1";
    public const string FileName = "layout-probe-crash.json";

    /// <summary>How deep the inner exceptions are followed.</summary>
    public const int MaxDepth = 8;

    public static QaLayoutProbeCrash From(Exception? exception, string source, string? stage, string generatedAtUtc)
    {
        var chain = new List<QaLayoutProbeCrashException>();
        for (var current = exception; current is not null && chain.Count < MaxDepth; current = current.InnerException)
        {
            chain.Add(QaLayoutProbeCrashException.From(current));
        }

        return new(SchemaId, generatedAtUtc, source, stage, chain);
    }
}

/// <summary>
/// SVA-83. Where the probe is right now (layout-probe-stage.json, rewritten in the launch's QA folder on every step): a
/// launch the script has to kill leaves no report and no crash record, and this says which screen, width and step it was
/// on and since when. Only the probe's own names: never a text, a server name or a path.
/// </summary>
/// <param name="Screen">The probe's name for the screen ("Overview", "ServerDetail.healthy"), or "" before the first one.</param>
/// <param name="Width">The width's name ("minimum", "narrow", "wide"), or "" outside a width.</param>
/// <param name="WidthDips">The width asked for, in DIPs; 0 outside a width.</param>
/// <param name="Step">What the probe is doing: one of <see cref="Steps"/>.</param>
/// <param name="StartedAtUtc">When that step began (ISO 8601, UTC).</param>
public sealed record QaLayoutProbeStage(string Schema, string Screen, string Width, int WidthDips, string Step, string StartedAtUtc)
{
    public const string SchemaId = "serveralyzer.qa.layout-probe-stage/1";
    public const string FileName = "layout-probe-stage.json";

    /// <summary>Longest name kept; anything longer is cut.</summary>
    public const int MaxNameLength = 64;

    /// <summary>The steps, in the order a screen goes through them; "report" and "exit" end the launch.</summary>
    public static readonly IReadOnlyList<string> Steps = ["start", "open", "resize", "settle", "measure", "check", "report", "exit"];

    public static QaLayoutProbeStage Create(string? screen, string? width, int widthDips, string step, DateTime startedAtUtc)
    {
        if (!Steps.Contains(step, StringComparer.Ordinal)) throw new ArgumentOutOfRangeException(nameof(step), step, "Not a probe step.");
        return new(SchemaId, SafeName(screen), SafeName(width), Math.Max(0, widthDips), step,
            startedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Keeps letters, digits, '.', '-' and '_' (the probe's own names are made of these); anything else becomes '_', so
    /// nothing that reached a name by mistake (a space, a path, a text) is written as it was.
    /// </summary>
    public static string SafeName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return string.Empty;
        var kept = name.Length > MaxNameLength ? name[..MaxNameLength] : name;
        return string.Concat(kept.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
    }

    /// <summary>The stage in one line, for the crash record: "Overview minimum settle".</summary>
    [JsonIgnore]
    public string Label => string.Join(' ', new[] { Screen, Width, Step }.Where(part => part.Length > 0));
}

/// <summary>One exception of a crash: its type, its HRESULT as 0x and eight hex digits, and the "at ..." frames only.</summary>
public sealed record QaLayoutProbeCrashException(string Type, string HResult, IReadOnlyList<string> Frames)
{
    public static QaLayoutProbeCrashException From(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var frames = (exception.StackTrace ?? string.Empty)
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("at ", StringComparison.Ordinal))
            .ToList();
        return new(exception.GetType().FullName ?? exception.GetType().Name, Hex(exception.HResult), frames);
    }

    public static string Hex(int code) => "0x" + code.ToString("X8", CultureInfo.InvariantCulture);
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

    /// <summary>Standard Narrow and Wide in DIPs of content: under a page's first breakpoint, and well above it.</summary>
    public const int StandardNarrowDips = 640;

    /// <inheritdoc cref="StandardNarrowDips"/>
    public const int StandardWideDips = 1280;

    /// <summary>
    /// SVA-83. The Standard widths the probe measures, narrowest first: the smallest window the app allows, then Narrow
    /// and Wide. The minimum is read from <see cref="WindowSizeConstraints.Standard"/>, never a second number: it is the
    /// OUTER window in physical pixels (MainWindow clamps every resize to it), so the content the person gets there is
    /// that width minus the window's non-client <paramref name="frameWidthPixels"/>, in DIPs at
    /// <paramref name="rasterizationScale"/>: the fewest whole DIPs whose pixels, rounded as the probe resizes, reach it.
    /// Never under the minimum (the clamp would widen the window and the width asked for would not be reached). An invalid
    /// scale counts as 1.
    /// </summary>
    public static IReadOnlyList<(string Name, int Dips)> StandardWidths(int frameWidthPixels, double rasterizationScale)
    {
        var scale = double.IsFinite(rasterizationScale) && rasterizationScale > 0 ? rasterizationScale : 1.0;
        var content = Math.Max(0, WindowSizeConstraints.Standard.MinWidth - Math.Max(0, frameWidthPixels));
        var minimum = Math.Max(0, (int)Math.Floor(content / scale) - 1);
        while (Math.Round(minimum * scale) < content) minimum++;
        return [("minimum", minimum), ("narrow", StandardNarrowDips), ("wide", StandardWideDips)];
    }

    /// <summary>
    /// SVA-83. Narrow (640) is not measured again on a screen that reaches there the same WidthStates state as at the
    /// minimum, which was measured with its full capture: the same layout with more room, so the minimum is the harder case
    /// of the two. Only when the minimum was really measured with a known state, the narrow check reached its width, and two
    /// readings of the state there agree (a state still changing is measured). A screen with no state (the sidebar) or a
    /// different one is always measured.
    /// </summary>
    public static bool SkipsNarrow(QaLayoutCapture? minimum, string width, int requestedDips, double clientWidthDips, string? state, string? stateAgain) =>
        width == "narrow"
        && minimum is { Width: "minimum", WidthState: { } measured }
        && WidthReached(minimum.WindowWidthDips, minimum.ClientWidthDips)
        && WidthReached(requestedDips, clientWidthDips)
        && string.Equals(measured, state, StringComparison.Ordinal)
        && string.Equals(state, stateAgain, StringComparison.Ordinal);

    /// <summary>
    /// SVA-73. The content really has the width the probe asked for (within <see cref="Tolerance"/>): the width decides the
    /// layout state. A display smaller than the window makes Windows cut it down; a screen measured at another width is an
    /// error, never a result.
    /// </summary>
    public static bool WidthReached(double requestedDips, double actualDips) =>
        double.IsFinite(actualDips) && Math.Abs(actualDips - requestedDips) <= Tolerance;

    /// <summary>
    /// SVA-73. The content is at least as tall as asked (within <see cref="Tolerance"/>). Taller is accepted, since the
    /// report records the real height; shorter is a window cut down by the display, an error.
    /// </summary>
    public static bool HeightReached(double requestedDips, double actualDips) =>
        double.IsFinite(actualDips) && actualDips >= requestedDips - Tolerance;

    /// <summary>
    /// SVA-73. A screen with no text is accepted only for the sidebar's icon rail, and only at the width really measured:
    /// under <paramref name="railBreakpoint"/>. At any wider window no text is still an error.
    /// </summary>
    public static bool AcceptsNoText(bool iconRailWhenNarrow, double clientWidthDips, double railBreakpoint) =>
        iconRailWhenNarrow && double.IsFinite(clientWidthDips) && clientWidthDips < railBreakpoint;

    public static IReadOnlyList<QaLayoutFinding> Analyze(IReadOnlyList<QaLayoutCapture> captures)
    {
        ArgumentNullException.ThrowIfNull(captures);
        var findings = new List<QaLayoutFinding>();
        foreach (var capture in captures)
        {
            void Add(string kind, string path, string detail) => findings.Add(new(capture.Width, kind, path, detail, capture.Screen));

            var texts = capture.Texts.Where(IsMeasurable).ToList();
            foreach (var text in texts)
            {
                if (text.IsTextTrimmed)
                {
                    Add("trimmed", text.Path, $"width {F(text.Width)}");
                }

                // A MaxLines text is meant to stop growing; its cut is the 'trimmed' finding above, not a clip.
                if (text.MaxLines == 0 && text.RequiredHeight > text.Height + Tolerance)
                {
                    Add("clipped-vertically", text.Path, $"needs {F(text.RequiredHeight)}, has {F(text.Height)}");
                }

                if (OutsideParent(text) is { } outside)
                {
                    Add("clipped-by-parent", text.Path, $"{outside} of {text.ClipPath}");
                }

                if (text.LineHeight > 0 && text.LineHeight < text.NaturalLineHeight * CrampedRatio)
                {
                    Add("cramped-line", text.Path, $"line {F(text.LineHeight)}, natural {F(text.NaturalLineHeight)}");
                }

                var (left, across) = text.Area is { } area ? (area.X, area.Width) : (capture.VisibleLeft, capture.VisibleWidth);
                if (text.Area is not { ScrollsAcross: true } && PastPage(text, left, across) is { } past)
                {
                    Add("past-page", text.Path, $"{past} of the visible width {F(across)}");
                }

                if (PastBottom(text) is { } below)
                {
                    Add("past-bottom", text.Path, below);
                }
            }

            for (var i = 0; i < texts.Count; i++)
            {
                for (var j = i + 1; j < texts.Count; j++)
                {
                    if (Overlaps(texts[i], texts[j]))
                    {
                        Add("overlap", texts[i].Path, texts[j].Path);
                    }
                }
            }
        }

        return findings;
    }

    /// <summary>
    /// SVA-21 PR A. A text whose box goes outside the nearest ancestor that clips it or has a fixed size (a button, a
    /// selector item) by more than <see cref="Tolerance"/>: what sticks out is cut, even when the text has the height it
    /// needs. The box is the text's own, widened as <see cref="DrawnWidth"/> says. Null when it fits or there is no such
    /// ancestor; else which sides stick out and by how much.
    /// </summary>
    public static string? OutsideParent(QaLayoutText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!double.IsFinite(text.ClipX) || !double.IsFinite(text.ClipY) || !double.IsFinite(text.ClipWidth) || !double.IsFinite(text.ClipHeight))
        {
            return null;
        }

        var width = DrawnWidth(text);
        var sides = new List<string>();
        Side(sides, "left", text.ClipX - text.X);
        Side(sides, "top", text.ClipY - text.Y);
        Side(sides, "right", text.X + width - (text.ClipX + text.ClipWidth));
        Side(sides, "bottom", text.Y + text.Height - (text.ClipY + text.ClipHeight));
        return sides.Count == 0 ? null : string.Join(", ", sides);
    }

    /// <summary>
    /// How wide a text is drawn. A text that does not wrap is drawn at the width it needs, even past its own box. SVA-84:
    /// one that is trimmed ends in "…" at its box, which is the "trimmed" finding, so only the box counts here; a trimmed
    /// text whose box itself sticks out is still a finding.
    /// </summary>
    private static double DrawnWidth(QaLayoutText text) =>
        !text.IsTextTrimmed && double.IsFinite(text.RequiredWidth) ? Math.Max(text.Width, text.RequiredWidth) : text.Width;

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
        var width = DrawnWidth(text);
        var sides = new List<string>();
        Side(sides, "left", visibleLeft - text.X);
        Side(sides, "right", text.X + width - (visibleLeft + visibleWidth));
        return sides.Count == 0 ? null : string.Join(", ", sides);
    }

    /// <summary>
    /// SVA-73. A text nobody can bring into view up and down: with no scroller moving it, its box sticks out of the visible
    /// area by more than <see cref="Tolerance"/>; inside a scroller, the viewport itself is lower than one line of the text
    /// (the rows around it took the room). Null when it can be read or the area is unknown.
    /// </summary>
    public static string? PastBottom(QaLayoutText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Area is not { } area || !double.IsFinite(area.Y) || !double.IsFinite(area.Height)) return null;
        if (area.ScrollsDown)
        {
            // SVA-73: the scroller's own viewport, not the area: a list whose scrolling is off (it grows and moves with the
            // page) can sit below the page's fold, where the area is empty, and still be scrolled into view.
            var shows = double.IsFinite(area.ScrollerShows) ? area.ScrollerShows : area.Height;
            var line = Math.Min(text.Height, text.NaturalLineHeight);
            return shows + Tolerance < line ? $"scroller shows {F(Math.Max(0, shows))}, one line needs {F(line)}" : null;
        }

        var sides = new List<string>();
        Side(sides, "top", area.Y - text.Y);
        Side(sides, "bottom", text.Y + text.Height - (area.Y + Math.Max(0, area.Height)));
        return sides.Count == 0 ? null : $"{string.Join(", ", sides)} of the visible height {F(Math.Max(0, area.Height))}";
    }

    /// <summary>
    /// SVA-73. How tall the nearest scroller that moves the text down shows: its viewport, cut by the scrollers outside it
    /// up to the next one that also scrolls down (which can bring it into view, so it cuts nothing), and by the page's
    /// height when none does. A scroller inside it whose scrolling is off is part of what it scrolls, so where it sits does
    /// not count (below the fold it can still be scrolled to), only its own height: squeezed, it still hides the text.
    /// NaN when no scroller moves the text down.
    /// </summary>
    public static double ScrollerShows(IReadOnlyList<QaLayoutScroller> innerToOuter, double pageHeight)
    {
        ArgumentNullException.ThrowIfNull(innerToOuter);
        var nearest = -1;
        var inner = double.PositiveInfinity;
        for (var i = 0; i < innerToOuter.Count && nearest < 0; i++)
        {
            if (innerToOuter[i].ScrollsDown) nearest = i;
            else inner = Math.Min(inner, innerToOuter[i].ViewportHeight);
        }

        if (nearest < 0) return double.NaN;
        var (top, bottom) = (innerToOuter[nearest].Top, innerToOuter[nearest].Top + innerToOuter[nearest].ViewportHeight);
        var outerScrolls = false;
        for (var i = nearest + 1; i < innerToOuter.Count; i++)
        {
            if (innerToOuter[i].ScrollsDown)
            {
                outerScrolls = true;
                break;
            }

            top = Math.Max(top, innerToOuter[i].Top);
            bottom = Math.Min(bottom, innerToOuter[i].Top + innerToOuter[i].ViewportHeight);
        }

        if (!outerScrolls)
        {
            top = Math.Max(top, 0);
            bottom = Math.Min(bottom, pageHeight);
        }

        return Math.Min(bottom - top, inner);
    }

    /// <summary>
    /// SVA-73. Which ancestor (innermost first) cuts what sticks out of a text: the nearest with a Clip, or with a fixed size
    /// unless it is a Canvas, which draws its children past its bounds (a chart's axis label centred on the base line).
    /// A scroller ends the search. -1 when none does.
    /// </summary>
    public static int CuttingAncestor(IReadOnlyList<QaLayoutAncestor> innerToOuter)
    {
        ArgumentNullException.ThrowIfNull(innerToOuter);
        for (var i = 0; i < innerToOuter.Count; i++)
        {
            var ancestor = innerToOuter[i];
            if (ancestor.IsScroller) return -1;
            if (ancestor.HasClip || (ancestor.HasFixedSize && !ancestor.IsCanvas)) return i;
        }

        return -1;
    }

    private static void Side(List<string> sides, string name, double overflow)
    {
        if (overflow > Tolerance) sides.Add($"{name} +{F(overflow)}");
    }

    /// <summary>
    /// Both rectangles share more than <see cref="Tolerance"/> DIPs on each axis. SVA-73: two texts in different scrollers
    /// (or one in none) are compared by the part of each that shows, since what is scrolled away covers nothing. A text
    /// behind a modal layer and one that is not never overlap: the layer is drawn over the inert page by design. Two texts
    /// on the same side of it are still compared.
    /// </summary>
    public static bool Overlaps(QaLayoutText a, QaLayoutText b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.BehindModal != b.BehindModal) return false;
        var clip = a.Area is not null && b.Area is not null && !string.Equals(a.Area.ScrollerPath, b.Area.ScrollerPath, StringComparison.Ordinal);
        var (first, second) = (Box(a, clip), Box(b, clip));
        var x = Math.Min(first.Right, second.Right) - Math.Max(first.Left, second.Left);
        var y = Math.Min(first.Bottom, second.Bottom) - Math.Max(first.Top, second.Top);
        return x > Tolerance && y > Tolerance;
    }

    private static (double Left, double Top, double Right, double Bottom) Box(QaLayoutText text, bool clip)
    {
        var (left, top, right, bottom) = (text.X, text.Y, text.X + text.Width, text.Y + text.Height);
        return clip && text.Area is { } area
            ? (Math.Max(left, area.X), Math.Max(top, area.Y), Math.Min(right, area.X + area.Width), Math.Min(bottom, area.Y + area.Height))
            : (left, top, right, bottom);
    }

    private static bool IsMeasurable(QaLayoutText text) =>
        double.IsFinite(text.Width) && double.IsFinite(text.Height) && text.Width > 0 && text.Height > 0;

    private static string F(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);
}
