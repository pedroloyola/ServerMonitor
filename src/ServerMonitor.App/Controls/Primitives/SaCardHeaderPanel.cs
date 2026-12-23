using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace ServerMonitor.App.Controls.Primitives;

/// <summary>
/// SVA-40: a card header whose first child is the title and the others its actions (Tab order = child order). The
/// actions sit right of the title while everything fits on one row and <see cref="ForceBelow"/> is off; otherwise they
/// go under it and wrap, so two pill buttons never clip at a narrow width or with large text (the rule is
/// <see cref="CardHeaderLayout"/>). A Panel, so a text-scale change re-measures it like any other layout.
/// </summary>
public sealed class SaCardHeaderPanel : Panel
{
    public static readonly DependencyProperty ForceBelowProperty = DependencyProperty.Register(
        nameof(ForceBelow), typeof(bool), typeof(SaCardHeaderPanel), new PropertyMetadata(false, OnLayoutChanged));

    public static readonly DependencyProperty ColumnSpacingProperty = DependencyProperty.Register(
        nameof(ColumnSpacing), typeof(double), typeof(SaCardHeaderPanel), new PropertyMetadata(16d, OnLayoutChanged));

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(SaCardHeaderPanel), new PropertyMetadata(12d, OnLayoutChanged));

    public static readonly DependencyProperty RowSpacingProperty = DependencyProperty.Register(
        nameof(RowSpacing), typeof(double), typeof(SaCardHeaderPanel), new PropertyMetadata(8d, OnLayoutChanged));

    private LayoutSize _titleOneLine;
    private List<LayoutSize> _actions = [];

    /// <summary>Set by the page's Narrow state: the actions go under the title, as on every other card.</summary>
    public bool ForceBelow
    {
        get => (bool)GetValue(ForceBelowProperty);
        set => SetValue(ForceBelowProperty, value);
    }

    /// <summary>Between the title and the actions on one row.</summary>
    public double ColumnSpacing
    {
        get => (double)GetValue(ColumnSpacingProperty);
        set => SetValue(ColumnSpacingProperty, value);
    }

    /// <summary>Between two actions on the same line.</summary>
    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    /// <summary>Between the title and the actions under it, and between two lines of actions.</summary>
    public double RowSpacing
    {
        get => (double)GetValue(RowSpacingProperty);
        set => SetValue(RowSpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count == 0)
        {
            return new Size(0, 0);
        }

        var unbounded = new Size(double.PositiveInfinity, double.PositiveInfinity);
        var title = Children[0];
        title.Measure(unbounded);
        _titleOneLine = new LayoutSize(title.DesiredSize.Width, title.DesiredSize.Height);
        _actions = [];
        foreach (var action in Children.Skip(1))
        {
            action.Measure(unbounded);
            _actions.Add(new LayoutSize(action.DesiredSize.Width, action.DesiredSize.Height));
        }

        var arrangement = Layout(availableSize.Width);
        title.Measure(new Size(arrangement.Title.Width, double.PositiveInfinity));
        for (var i = 0; i < arrangement.Actions.Count; i++)
        {
            Children[i + 1].Measure(new Size(arrangement.Actions[i].Width, double.PositiveInfinity));
        }

        return new Size(arrangement.Size.Width, arrangement.Size.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count == 0)
        {
            return finalSize;
        }

        var arrangement = Layout(finalSize.Width);
        Children[0].Arrange(ToRect(arrangement.Title));
        for (var i = 0; i < arrangement.Actions.Count; i++)
        {
            Children[i + 1].Arrange(ToRect(arrangement.Actions[i]));
        }

        return new Size(finalSize.Width, arrangement.Size.Height);
    }

    private CardHeaderArrangement Layout(double width)
    {
        var rowWidth = _actions.Sum(a => a.Width) + (Math.Max(0, _actions.Count - 1) * Spacing);
        var bounded = double.IsInfinity(width) ? _titleOneLine.Width + ColumnSpacing + rowWidth : width;
        var title = Children[0];
        return CardHeaderLayout.Arrange(
            bounded, _titleOneLine,
            w =>
            {
                title.Measure(new Size(w, double.PositiveInfinity));
                return new LayoutSize(title.DesiredSize.Width, title.DesiredSize.Height);
            },
            _actions, ColumnSpacing, Spacing, RowSpacing, MinHeight, ForceBelow);
    }

    private static Rect ToRect(LayoutSlot slot) => new(slot.X, slot.Y, Math.Max(0, slot.Width), Math.Max(0, slot.Height));

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((SaCardHeaderPanel)d).InvalidateMeasure();
}
