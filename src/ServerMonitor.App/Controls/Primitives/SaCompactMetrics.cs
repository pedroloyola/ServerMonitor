using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace ServerMonitor.App.Controls.Primitives;

/// <summary>
/// SVA-73 (Figma 05 sec. 15b, 373:474): the Compact row's metric band - three equal columns (CPU, RAM, DISCO) side by
/// side, each a column panel holding one <see cref="SaCompactMetricLine"/> and its bar. While every label and value fits
/// on one line (every case at 100 % and 150 %) it lays out like the 3 × * Grid it replaces, gap 16. When one column's
/// line no longer fits, ALL three lines put the label above the value (373:521), so a row never mixes the two layouts;
/// the gap drops to 8 only when 16 leaves a column too narrow. Decided by measurement (<see cref="CompactMetricsMath"/>).
/// </summary>
public sealed partial class SaCompactMetrics : Panel
{
    public static readonly DependencyProperty ColumnSpacingProperty = DependencyProperty.Register(
        nameof(ColumnSpacing), typeof(double), typeof(SaCompactMetrics), new PropertyMetadata(16d, OnLayoutChanged));

    public static readonly DependencyProperty NarrowColumnSpacingProperty = DependencyProperty.Register(
        nameof(NarrowColumnSpacing), typeof(double), typeof(SaCompactMetrics), new PropertyMetadata(8d, OnLayoutChanged));

    private double _columnWidth;
    private double _gap;

    /// <summary>The gap between two columns (SaSpace16).</summary>
    public double ColumnSpacing
    {
        get => (double)GetValue(ColumnSpacingProperty);
        set => SetValue(ColumnSpacingProperty, value);
    }

    /// <summary>The gap when <see cref="ColumnSpacing"/> leaves a column too narrow for its line (SaSpace8).</summary>
    public double NarrowColumnSpacing
    {
        get => (double)GetValue(NarrowColumnSpacingProperty);
        set => SetValue(NarrowColumnSpacingProperty, value);
    }

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((SaCompactMetrics)d).InvalidateMeasure();

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = Children.Count;
        if (count == 0)
        {
            return new Size(0, 0);
        }

        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        var lines = new SaCompactMetricLine?[count];
        var needs = new List<CompactMetricsMath.Need>(count);
        for (var i = 0; i < count; i++)
        {
            lines[i] = LineOf(Children[i]);
            if (lines[i] is { } line)
            {
                needs.Add(line.MeasureNeed());
            }
        }

        var decision = CompactMetricsMath.Decide(needs, width, count, ColumnSpacing, NarrowColumnSpacing);
        _columnWidth = decision.ColumnWidth;
        _gap = decision.Gap;

        double height = 0;
        for (var i = 0; i < count; i++)
        {
            lines[i]?.SetStacked(decision.Stacked);
            Children[i].Measure(new Size(_columnWidth, double.PositiveInfinity));
            height = Math.Max(height, Children[i].DesiredSize.Height);
        }

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (var i = 0; i < Children.Count; i++)
        {
            Children[i].Arrange(new Rect(i * (_columnWidth + _gap), 0, _columnWidth, finalSize.Height));
        }

        return finalSize;
    }

    private static SaCompactMetricLine? LineOf(UIElement column) => column switch
    {
        SaCompactMetricLine line => line,
        Panel panel => panel.Children.OfType<SaCompactMetricLine>().FirstOrDefault(),
        _ => null,
    };
}

/// <summary>
/// SVA-73: one metric's label and value (two TextBlock children, in that order). Inline (today's 112:9445 design): the
/// label in a slot of 50 while it fits, then the value 4 after it, both centred on the line. Stacked (373:521, chosen by
/// <see cref="SaCompactMetrics"/>): the label, 2, then the value, both aligned left; a label wider than the column trims
/// with an ellipsis (its tooltip from <see cref="SaTrimmedToolTip"/>). The value is measured against
/// <see cref="ReserveText"/> ("100%") too, so the layout does not change with the server's numbers. That reserve is a
/// third child of the line, in the visual tree but never seen (opacity 0, not hit-testable, Raw for UI Automation),
/// so it gets the Windows text size the way the value does, also when that size changes while the window is open.
/// </summary>
public sealed partial class SaCompactMetricLine : Panel
{
    /// <summary>The label slot while it fits (the value sits at x54 in all three columns, R-4).</summary>
    public const double LabelSlot = 50;

    /// <summary>Label to value, inline (Figma g4).</summary>
    public const double InlineGap = 4;

    /// <summary>Label to value, stacked (373:521, g2).</summary>
    public const double StackedGap = 2;

    public static readonly DependencyProperty ReserveTextProperty = DependencyProperty.Register(
        nameof(ReserveText), typeof(string), typeof(SaCompactMetricLine), new PropertyMetadata("100%", OnLayoutChanged));

    private readonly TextBlock _reserve;
    private bool _stacked;

    public SaCompactMetricLine()
    {
        // Added before the XAML content, so it is Children[0]; Parts() skips it, the label and the value come next.
        _reserve = new TextBlock { TextWrapping = TextWrapping.NoWrap, Opacity = 0, IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(_reserve, AccessibilityView.Raw);
        Children.Add(_reserve);
    }

    /// <summary>The widest value the line must hold whatever the reading ("100%").</summary>
    public string ReserveText
    {
        get => (string)GetValue(ReserveTextProperty);
        set => SetValue(ReserveTextProperty, value);
    }

    /// <summary>True while the label sits above the value (set by the band).</summary>
    public bool IsStacked => _stacked;

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((SaCompactMetricLine)d).InvalidateMeasure();

    internal void SetStacked(bool stacked)
    {
        if (_stacked != stacked)
        {
            _stacked = stacked;
            InvalidateMeasure();
        }
    }

    /// <summary>The widths this line needs inline and stacked, from its texts' untrimmed sizes.</summary>
    internal CompactMetricsMath.Need MeasureNeed()
    {
        var (label, value) = Parts();
        var infinite = new Size(double.PositiveInfinity, double.PositiveInfinity);
        label?.Measure(infinite);
        value?.Measure(infinite);
        var labelWidth = label?.DesiredSize.Width ?? 0;
        var valueWidth = Math.Max(value?.DesiredSize.Width ?? 0, ReserveWidth(value as TextBlock));
        // The texts were just measured with no width, so their DesiredSize is now untrimmed. The line's own
        // MeasureOverride must measure them again against the column, even when the column width and the mode
        // are the same as last time (a measure the layout would otherwise skip), or a trimmed label could keep its
        // full size and lose its ellipsis and tooltip after a live resize.
        InvalidateMeasure();
        return new CompactMetricsMath.Need(labelWidth + InlineGap + valueWidth, Math.Max(labelWidth, valueWidth));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var (label, value) = Parts();
        var width = availableSize.Width;
        var infinite = new Size(double.PositiveInfinity, double.PositiveInfinity);
        _reserve.Measure(infinite);
        value?.Measure(_stacked ? new Size(width, double.PositiveInfinity) : infinite);
        var valueSize = value?.DesiredSize ?? new Size(0, 0);
        if (_stacked)
        {
            label?.Measure(new Size(width, double.PositiveInfinity));
            var labelSize = label?.DesiredSize ?? new Size(0, 0);
            return new Size(Math.Max(labelSize.Width, valueSize.Width), labelSize.Height + StackedGap + valueSize.Height);
        }

        label?.Measure(infinite);
        var inline = label?.DesiredSize ?? new Size(0, 0);
        return new Size(InlineLabelSlot(inline.Width, valueSize.Width, width) + InlineGap + valueSize.Width, Math.Max(inline.Height, valueSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (label, value) = Parts();
        var labelSize = label?.DesiredSize ?? new Size(0, 0);
        var valueSize = value?.DesiredSize ?? new Size(0, 0);
        _reserve.Arrange(new Rect(0, 0, _reserve.DesiredSize.Width, _reserve.DesiredSize.Height));
        if (_stacked)
        {
            label?.Arrange(new Rect(0, 0, finalSize.Width, labelSize.Height));
            value?.Arrange(new Rect(0, labelSize.Height + StackedGap, finalSize.Width, valueSize.Height));
            return finalSize;
        }

        var slot = InlineLabelSlot(labelSize.Width, valueSize.Width, finalSize.Width);
        label?.Arrange(new Rect(0, (finalSize.Height - labelSize.Height) / 2, slot, labelSize.Height));
        value?.Arrange(new Rect(slot + InlineGap, (finalSize.Height - valueSize.Height) / 2, valueSize.Width, valueSize.Height));
        return finalSize;
    }

    /// <summary>Today's slot: 50 while it fits, never less than the label once the line is inline, yielding to the value.</summary>
    internal static double InlineLabelSlot(double label, double value, double width) =>
        Math.Max(0, Math.Min(Math.Max(LabelSlot, label), (double.IsInfinity(width) ? double.MaxValue : width) - InlineGap - value));

    private (UIElement? Label, UIElement? Value) Parts()
    {
        UIElement? label = null;
        foreach (var child in Children)
        {
            if (ReferenceEquals(child, _reserve))
            {
                continue;
            }

            if (label is null)
            {
                label = child;
            }
            else
            {
                return (label, child);
            }
        }

        return (label, null);
    }

    private double ReserveWidth(TextBlock? value)
    {
        if (value is null || string.IsNullOrEmpty(ReserveText))
        {
            return 0;
        }

        _reserve.FontSize = value.FontSize;
        _reserve.FontWeight = value.FontWeight;
        _reserve.FontFamily = value.FontFamily;
        _reserve.CharacterSpacing = value.CharacterSpacing;
        _reserve.IsTextScaleFactorEnabled = value.IsTextScaleFactorEnabled;
        _reserve.Text = ReserveText;
        _reserve.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return _reserve.DesiredSize.Width;
    }
}

/// <summary>The pure decision of <see cref="SaCompactMetrics"/>, kept apart so it is tested without a window.</summary>
public static class CompactMetricsMath
{
    /// <summary>A line's untrimmed width inline (label + 4 + value) and stacked (the wider of the two).</summary>
    public readonly record struct Need(double Inline, double Stacked);

    public readonly record struct Decision(bool Stacked, double Gap, double ColumnWidth);

    /// <summary>
    /// Stacked when any line no longer fits inline at the regular gap (the rows keep today's design while they fit);
    /// then the narrow gap only when the regular one leaves a column narrower than a line needs.
    /// </summary>
    public static Decision Decide(IReadOnlyList<Need> needs, double width, int columns, double gap, double narrowGap)
    {
        static double Column(double width, int columns, double gap) =>
            columns <= 0 ? 0 : Math.Max(0, (width - (columns - 1) * gap) / columns);

        const double Tolerance = 0.5;
        var regular = Column(width, columns, gap);
        var stacked = needs.Any(n => n.Inline > regular + Tolerance);
        var fitsRegular = needs.All(n => (stacked ? n.Stacked : n.Inline) <= regular + Tolerance);
        var chosen = fitsRegular ? gap : narrowGap;
        return new Decision(stacked, chosen, Column(width, columns, chosen));
    }
}

/// <summary>
/// SVA-73 (373:474 summary): two texts on one line while both fit - the first takes the rest (it trims), the second hugs
/// the right edge, both centred - else the second goes under the first, <see cref="LineSpacing"/> below, aligned left.
/// </summary>
public sealed partial class SaSplitLinePanel : Panel
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(SaSplitLinePanel), new PropertyMetadata(12d, OnLayoutChanged));

    public static readonly DependencyProperty LineSpacingProperty = DependencyProperty.Register(
        nameof(LineSpacing), typeof(double), typeof(SaSplitLinePanel), new PropertyMetadata(2d, OnLayoutChanged));

    private bool _stacked;

    /// <summary>The smallest gap between the two texts on one line.</summary>
    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    /// <summary>The gap when the second text goes under the first.</summary>
    public double LineSpacing
    {
        get => (double)GetValue(LineSpacingProperty);
        set => SetValue(LineSpacingProperty, value);
    }

    /// <summary>True while the second text sits under the first.</summary>
    public bool IsStacked => _stacked;

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((SaSplitLinePanel)d).InvalidateMeasure();

    /// <summary>Pure: both texts fit on one line (a collapsed second text takes no gap).</summary>
    public static bool FitsOnOneLine(double first, double second, double spacing, double width) =>
        first + (second > 0 ? spacing + second : 0) <= width + 0.5;

    protected override Size MeasureOverride(Size availableSize)
    {
        var (first, second) = Parts();
        var width = availableSize.Width;
        var infinite = new Size(double.PositiveInfinity, double.PositiveInfinity);
        first?.Measure(infinite);
        second?.Measure(infinite);
        var a = Visible(first);
        var b = Visible(second);
        _stacked = !double.IsInfinity(width) && !FitsOnOneLine(a.Width, b.Width, Spacing, width);
        if (_stacked)
        {
            first?.Measure(new Size(width, double.PositiveInfinity));
            second?.Measure(new Size(width, double.PositiveInfinity));
            a = Visible(first);
            b = Visible(second);
            return new Size(Math.Max(a.Width, b.Width), a.Height + (b.Height > 0 ? LineSpacing + b.Height : 0));
        }

        var rest = double.IsInfinity(width) ? a.Width : width - (b.Width > 0 ? Spacing + b.Width : 0);
        first?.Measure(new Size(Math.Max(0, rest), double.PositiveInfinity));
        return new Size(a.Width + (b.Width > 0 ? Spacing + b.Width : 0), Math.Max(a.Height, b.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (first, second) = Parts();
        var a = Visible(first);
        var b = Visible(second);
        if (_stacked)
        {
            first?.Arrange(new Rect(0, 0, finalSize.Width, a.Height));
            second?.Arrange(new Rect(0, a.Height + LineSpacing, finalSize.Width, b.Height));
            return finalSize;
        }

        var rest = Math.Max(0, finalSize.Width - (b.Width > 0 ? Spacing + b.Width : 0));
        first?.Arrange(new Rect(0, (finalSize.Height - a.Height) / 2, rest, a.Height));
        second?.Arrange(new Rect(finalSize.Width - b.Width, (finalSize.Height - b.Height) / 2, b.Width, b.Height));
        return finalSize;
    }

    private (UIElement? First, UIElement? Second) Parts() =>
        (Children.Count > 0 ? Children[0] : null, Children.Count > 1 ? Children[1] : null);

    private static Size Visible(UIElement? element) =>
        element is null || element.Visibility == Visibility.Collapsed ? new Size(0, 0) : element.DesiredSize;
}
