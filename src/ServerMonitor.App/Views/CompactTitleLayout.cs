namespace ServerMonitor.App.Views;

/// <summary>
/// UI.8 Prism R-3: what the Compact title strip shows at a given width, decided by MEASUREMENT (no pixel breakpoint).
/// SVA-73 (Figma 05 sec. 15b, 373:474): when space runs out the wordmark gives way first - it trims with an ellipsis down
/// to its minimum - then "Expandir" narrows its padding (14 to 8), then drops its text (icon only), then the mark goes,
/// then the wordmark collapses. The native captions are never overlapped (their reserve is outside <c>available</c>).
/// Pure.
/// </summary>
internal static class CompactTitleLayout
{
    /// <summary>Gap between mark, wordmark and button (SaSpace12, Figma g12).</summary>
    public const double Gap = 12;

    /// <summary>The icon-only button (36x36, Figma h36).</summary>
    public const double IconButtonWidth = 36;

    /// <summary>Below this the wordmark is collapsed rather than shown as an ellipsis stub.</summary>
    public const double MinimumWordmark = 40;

    /// <summary>The button's side padding with its text (today's 112:9430).</summary>
    public const double Padding = 14;

    /// <summary>The side padding when the strip is narrow (373:1071).</summary>
    public const double NarrowPadding = 8;

    public readonly record struct Decision(bool ShowExpandText, bool ShowMark, bool ShowWordmark, bool NarrowButton = false);

    /// <param name="available">Strip width between the left padding and the caption reserve (W − 20 − R).</param>
    /// <param name="mark">The brand mark's width.</param>
    /// <param name="wordmark">The wordmark's DESIRED (untrimmed) width.</param>
    /// <param name="buttonWithText">The "Expandir" button's desired width with its text at <see cref="Padding"/>.</param>
    public static Decision Decide(double available, double mark, double wordmark, double buttonWithText)
    {
        var shortest = Math.Min(wordmark, MinimumWordmark);
        bool Fits(double button) => available >= mark + Gap + shortest + Gap + button;

        var narrow = buttonWithText - 2 * (Padding - NarrowPadding);
        var showText = Fits(buttonWithText) || Fits(narrow);
        var narrowButton = showText && !Fits(buttonWithText);
        var button = !showText ? IconButtonWidth : narrowButton ? narrow : buttonWithText;
        var showMark = available >= mark + Gap + button;
        var forWordmark = available - button - Gap - (showMark ? mark + Gap : 0);
        return new Decision(showText, showMark, forWordmark >= MinimumWordmark, narrowButton);
    }
}
