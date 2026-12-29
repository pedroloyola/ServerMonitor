using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace ServerMonitor.App.Controls.Primitives;

/// <summary>
/// SVA-73: the panel twin of <see cref="SaWrapLayout"/> for a few fixed children (a row of buttons). Left to right like
/// a horizontal StackPanel with the same spacing while they fit on one line (every case at 100 %); a child that would
/// end past the width starts a new line. A collapsed child takes no room and no gap, as in a StackPanel. Positions from
/// <see cref="WrapLayoutMath"/>.
/// </summary>
public sealed partial class SaWrapPanel : Panel
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(SaWrapPanel), new PropertyMetadata(0d, OnLayoutChanged));

    public static readonly DependencyProperty LineSpacingProperty = DependencyProperty.Register(
        nameof(LineSpacing), typeof(double), typeof(SaWrapPanel), new PropertyMetadata(0d, OnLayoutChanged));

    private Rect[] _slots = [];

    /// <summary>The gap between two children on the same line.</summary>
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
        ((SaWrapPanel)d).InvalidateMeasure();

    protected override Size MeasureOverride(Size availableSize)
    {
        var sizes = new List<Size?>(Children.Count);
        foreach (var child in Children)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            sizes.Add(child.Visibility == Visibility.Collapsed ? null : child.DesiredSize);
        }

        var (slots, extent) = WrapLayoutMath.PlaceShown(sizes, availableSize.Width, Spacing, LineSpacing);
        _slots = slots;
        return extent;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (var i = 0; i < Children.Count && i < _slots.Length; i++)
            Children[i].Arrange(_slots[i]);
        return finalSize;
    }
}
