namespace ServerMonitor.App.Views;

/// <summary>
/// SVA-21 PR A. The width of the three Settings theme items (Sistema / Claro / Escuro). It stays a fixed number, the same
/// for the three, so the track's drag is stable (an auto width re-measures when the label under the pointer turns
/// Medium and cancels the drag). The number follows the text scale through the label itself: at least the design's 88,
/// and wide enough for the icon, the gap and the widest label measured in Medium (the checked weight) at the current
/// scale. Measured, not 88 × scale: Windows enlarges small text more than linearly. Pure, unit-tested without a window.
/// </summary>
internal static class SettingsThemeItemLayout
{
    /// <summary>The design width (UI.5 theme item 112:7925), and the minimum at any scale.</summary>
    internal const double MinimumWidth = 88;

    /// <summary>The icon (14) and the gap after it (5); the icon keeps its size at every text scale.</summary>
    internal const double IconAndGap = 14 + 5;

    /// <summary>Room left on each side of the content so a longer label never touches the pill's rounded ends.</summary>
    internal const double SidePadding = 12;

    /// <summary>
    /// The item width for the widest label's one-line width in Medium (DIPs). Rounded up to a whole DIP, so a re-measure
    /// that moves the label by a fraction never changes it. Not a finite positive width: the minimum.
    /// </summary>
    internal static double Width(double widestMediumLabel) =>
        double.IsFinite(widestMediumLabel) && widestMediumLabel > 0
            ? Math.Max(MinimumWidth, Math.Ceiling(widestMediumLabel + IconAndGap + 2 * SidePadding))
            : MinimumWidth;
}
