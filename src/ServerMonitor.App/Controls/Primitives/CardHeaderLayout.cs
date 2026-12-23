namespace ServerMonitor.App.Controls.Primitives;

/// <summary>One measured size (device independent pixels).</summary>
internal readonly record struct LayoutSize(double Width, double Height);

/// <summary>Where one child goes.</summary>
internal readonly record struct LayoutSlot(double X, double Y, double Width, double Height);

/// <summary>The title slot, one slot per action (in order) and the total size.</summary>
internal sealed record CardHeaderArrangement(LayoutSlot Title, IReadOnlyList<LayoutSlot> Actions, LayoutSize Size, bool ActionsBelow);

/// <summary>
/// SVA-40: the pure rule of <see cref="SaCardHeaderPanel"/> (unit-tested). Side by side - the title on the left, the
/// actions on the right of the same row, centred - when the title's one-line width, the gap and every action fit and
/// <paramref name="forceBelow"/> is off (the page's Narrow state, like every other card). Otherwise the actions go under
/// the title, left-aligned, and wrap to a new line whenever the next one would pass the width; an action wider than
/// the whole width gets the whole width. Nothing is ever placed past <paramref name="width"/>.
/// </summary>
internal static class CardHeaderLayout
{
    internal static CardHeaderArrangement Arrange(
        double width, LayoutSize titleOneLine, Func<double, LayoutSize> titleAt, IReadOnlyList<LayoutSize> actions,
        double columnGap, double actionSpacing, double rowSpacing, double minHeight, bool forceBelow)
    {
        var rowWidth = actions.Sum(a => a.Width) + (Math.Max(0, actions.Count - 1) * actionSpacing);
        if (!forceBelow && actions.Count > 0 && titleOneLine.Width + columnGap + rowWidth <= width)
        {
            var height = Math.Max(minHeight, Math.Max(titleOneLine.Height, actions.Max(a => a.Height)));
            var slots = new List<LayoutSlot>(actions.Count);
            var x = width - rowWidth;
            foreach (var action in actions)
            {
                slots.Add(new LayoutSlot(x, (height - action.Height) / 2, action.Width, action.Height));
                x += action.Width + actionSpacing;
            }

            var titleWidth = width - columnGap - rowWidth;
            return new CardHeaderArrangement(
                new LayoutSlot(0, (height - titleOneLine.Height) / 2, titleWidth, titleOneLine.Height), slots, new LayoutSize(width, height), false);
        }

        var title = titleAt(width);
        var titleHeight = Math.Max(title.Height, actions.Count == 0 ? minHeight : 0);
        var below = new List<LayoutSlot>(actions.Count);
        var y = titleHeight + (actions.Count > 0 ? rowSpacing : 0);
        double lineX = 0, lineHeight = 0;
        foreach (var action in actions)
        {
            var actionWidth = Math.Min(action.Width, width);
            if (lineX > 0 && lineX + actionWidth > width)
            {
                y += lineHeight + rowSpacing;
                lineX = 0;
                lineHeight = 0;
            }

            below.Add(new LayoutSlot(lineX, y, actionWidth, action.Height));
            lineX += actionWidth + actionSpacing;
            lineHeight = Math.Max(lineHeight, action.Height);
        }

        var total = actions.Count > 0 ? y + lineHeight : titleHeight;
        return new CardHeaderArrangement(new LayoutSlot(0, 0, width, title.Height), below, new LayoutSize(width, total), true);
    }
}
