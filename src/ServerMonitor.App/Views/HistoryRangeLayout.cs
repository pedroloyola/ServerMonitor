namespace ServerMonitor.App.Views;

/// <summary>
/// How the five History range items share the width of their track. They are equal, as in the design, whenever every
/// label fits an equal share, and always at a text size of 100 %. When a larger text in a narrow window leaves the
/// longest label ("30 days") without room in an equal share, each item gets what its own label needs and the room left
/// is split evenly, so the short labels ("1 h", "6 h") give up the space they do not use and every label shows whole.
/// Pure, unit-tested without a window.
/// </summary>
internal static class HistoryRangeLayout
{
    /// <summary>What the track keeps for itself: 4 of padding on each side and four gaps of 4 between the five items.</summary>
    internal const double TrackPaddingAndGaps = 2 * 4 + 4 * 4;

    /// <summary>
    /// The width of each item, or null for equal items: at 100 %, when every label fits an equal share, when the labels
    /// are not measured yet, and when not even the labels' own widths fit (sharing would then cut the short ones too).
    /// </summary>
    /// <param name="room">The track's width without <see cref="TrackPaddingAndGaps"/>.</param>
    /// <param name="labels">Each label's one-line width in Medium (the checked weight), so a selection never moves the items.</param>
    /// <param name="sidePadding">The padding on each side of a label.</param>
    /// <param name="textScale">The Windows text scale.</param>
    internal static double[]? ItemWidths(double room, IReadOnlyList<double> labels, double sidePadding, double textScale)
    {
        if (!(textScale > 1) || !double.IsFinite(room) || labels.Count == 0 || labels.Any(l => !double.IsFinite(l) || l <= 0))
            return null;

        // A whole DIP up, so rounding never takes the last fraction of a letter.
        var needs = labels.Select(l => Math.Ceiling(l) + 2 * sidePadding).ToArray();
        if (needs.Max() <= room / needs.Length) return null;

        var spare = room - needs.Sum();
        return spare < 0 ? null : needs.Select(need => need + spare / needs.Length).ToArray();
    }
}
