using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace ServerMonitor.App.Controls.Primitives;

/// <summary>
/// SVA-73: a horizontal ItemsRepeater layout that starts a new line when the next item no longer fits, instead of
/// running past its container. While every item fits on one line it places them exactly like a horizontal
/// <see cref="StackLayout"/> with the same spacing (left to right, the line as tall as the tallest item), so at 100 %
/// nothing moves; only a larger Windows text size makes it wrap. The positions come from <see cref="WrapLayoutMath"/>.
/// </summary>
public sealed partial class SaWrapLayout : NonVirtualizingLayout
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(SaWrapLayout), new PropertyMetadata(0d, OnLayoutChanged));

    public static readonly DependencyProperty LineSpacingProperty = DependencyProperty.Register(
        nameof(LineSpacing), typeof(double), typeof(SaWrapLayout), new PropertyMetadata(0d, OnLayoutChanged));

    private Rect[] _slots = [];

    /// <summary>The gap between two items on the same line.</summary>
    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    /// <summary>The gap between two lines.</summary>
    public double LineSpacing
    {
        get => (double)GetValue(LineSpacingProperty);
        set => SetValue(LineSpacingProperty, value);
    }

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((SaWrapLayout)d).InvalidateMeasure();

    protected override Size MeasureOverride(NonVirtualizingLayoutContext context, Size availableSize)
    {
        var sizes = new List<Size>(context.Children.Count);
        foreach (var child in context.Children)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            sizes.Add(child.DesiredSize);
        }

        var (slots, extent) = WrapLayoutMath.Place(sizes, availableSize.Width, Spacing, LineSpacing);
        _slots = slots;
        return extent;
    }

    protected override Size ArrangeOverride(NonVirtualizingLayoutContext context, Size finalSize)
    {
        var children = context.Children;
        for (var i = 0; i < children.Count && i < _slots.Length; i++)
            children[i].Arrange(_slots[i]);
        return finalSize;
    }
}

/// <summary>The pure placement of <see cref="SaWrapLayout"/>, kept apart so it is tested without a window.</summary>
public static class WrapLayoutMath
{
    /// <summary>
    /// Places the items left to right and moves an item to a new line when it would end past <paramref name="width"/>
    /// (an item wider than the whole width still gets a line of its own). Each line is as tall as its tallest item and
    /// every item takes that height, as in a horizontal StackLayout. Returns each item's slot and the size used.
    /// </summary>
    public static (Rect[] Slots, Size Extent) Place(IReadOnlyList<Size> sizes, double width, double spacing, double lineSpacing)
    {
        var slots = new Rect[sizes.Count];
        double x = 0, y = 0, lineHeight = 0, extentWidth = 0;
        var lineStart = 0;
        for (var i = 0; i < sizes.Count; i++)
        {
            var size = sizes[i];
            var startsLine = i == lineStart;
            if (!startsLine && x + spacing + size.Width > width + 0.5)
            {
                CloseLine(slots, lineStart, i, lineHeight);
                y += lineHeight + lineSpacing;
                x = 0;
                lineHeight = 0;
                lineStart = i;
                startsLine = true;
            }

            if (!startsLine) x += spacing;
            slots[i] = new Rect(x, y, size.Width, size.Height);
            x += size.Width;
            lineHeight = Math.Max(lineHeight, size.Height);
            extentWidth = Math.Max(extentWidth, x);
        }

        CloseLine(slots, lineStart, sizes.Count, lineHeight);
        return (slots, new Size(extentWidth, sizes.Count == 0 ? 0 : y + lineHeight));
    }

    /// <summary>
    /// <see cref="Place"/> for children that can be collapsed (null): they get an empty slot and add no gap, so the shown
    /// ones land exactly where they would without them.
    /// </summary>
    public static (Rect[] Slots, Size Extent) PlaceShown(IReadOnlyList<Size?> sizes, double width, double spacing, double lineSpacing)
    {
        var (placed, extent) = Place(sizes.OfType<Size>().ToList(), width, spacing, lineSpacing);
        var slots = new Rect[sizes.Count];
        var next = 0;
        for (var i = 0; i < sizes.Count; i++)
            slots[i] = sizes[i] is null ? new Rect(0, 0, 0, 0) : placed[next++];
        return (slots, extent);
    }

    private static void CloseLine(Rect[] slots, int from, int to, double lineHeight)
    {
        for (var i = from; i < to; i++)
            slots[i] = new Rect(slots[i].X, slots[i].Y, slots[i].Width, lineHeight);
    }
}
