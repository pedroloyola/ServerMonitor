using Microsoft.UI.Xaml;
using ServerMonitor.App.Services;

namespace ServerMonitor.App.Controls.Primitives;

/// <summary>
/// UI.6: page breakpoints use available CONTENT width, never the window including its sidebar.
/// SVA-21: with <see cref="ScalesWithText"/> the width compared is the content width divided by the Windows text scale
/// (<see cref="TextScaleSource.EffectiveWidth"/>), so a breakpoint that exists for the text moves with the text: at 100 %
/// nothing changes, at 200 % a 700 breakpoint is crossed at 1400. The trigger listens to the shared source (held weakly
/// there, nothing per text block) and re-evaluates when the scale changes while the page is open.
/// </summary>
public sealed class SaContentWidthTrigger : StateTriggerBase, ITextScaleListener
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(FrameworkElement), typeof(SaContentWidthTrigger), new PropertyMetadata(null, SourceChanged));
    public FrameworkElement? Source { get => (FrameworkElement?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }

    private static void SourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var trigger = (SaContentWidthTrigger)sender;
        if (args.OldValue is FrameworkElement previous)
        {
            previous.SizeChanged -= trigger.OnSizeChanged;
            previous.Loaded -= trigger.OnLoaded;
        }
        if (args.NewValue is FrameworkElement current)
        {
            current.SizeChanged += trigger.OnSizeChanged;
            current.Loaded += trigger.OnLoaded;
            trigger.Width = current.ActualWidth;
        }
    }
    private void OnSizeChanged(object sender, SizeChangedEventArgs args) => Width = args.NewSize.Width;
    private void OnLoaded(object sender, RoutedEventArgs args) => Width = ((FrameworkElement)sender).ActualWidth;

    public static readonly DependencyProperty WidthProperty = DependencyProperty.Register(nameof(Width), typeof(double), typeof(SaContentWidthTrigger), new PropertyMetadata(0d, Changed));
    public static readonly DependencyProperty MinWidthProperty = DependencyProperty.Register(nameof(MinWidth), typeof(double), typeof(SaContentWidthTrigger), new PropertyMetadata(0d, Changed));
    public static readonly DependencyProperty MaxWidthProperty = DependencyProperty.Register(nameof(MaxWidth), typeof(double), typeof(SaContentWidthTrigger), new PropertyMetadata(double.MaxValue, Changed));
    public static readonly DependencyProperty ScalesWithTextProperty = DependencyProperty.Register(nameof(ScalesWithText), typeof(bool), typeof(SaContentWidthTrigger), new PropertyMetadata(false, ScalesWithTextChanged));
    public double Width { get => (double)GetValue(WidthProperty); set => SetValue(WidthProperty,value); }
    public double MinWidth { get => (double)GetValue(MinWidthProperty); set => SetValue(MinWidthProperty,value); }
    public double MaxWidth { get => (double)GetValue(MaxWidthProperty); set => SetValue(MaxWidthProperty,value); }

    /// <summary>SVA-21: compare the content width divided by the text scale. Off by default: other pages are unchanged.</summary>
    public bool ScalesWithText { get => (bool)GetValue(ScalesWithTextProperty); set => SetValue(ScalesWithTextProperty, value); }

    public static bool Matches(double width, double min, double max) => width >= min && width < max;

    /// <summary>The trigger's rule: the effective width (divided by the scale when it scales with text) within [min, max).</summary>
    public static bool Matches(double width, double min, double max, bool scalesWithText, double scale) =>
        Matches(scalesWithText ? TextScaleSource.EffectiveWidth(width, scale) : width, min, max);

    void ITextScaleListener.OnTextScaleChanged(double scale) => Evaluate();

    private static void ScalesWithTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var trigger = (SaContentWidthTrigger)d;
        if ((bool)e.NewValue) SystemTextScale.Shared.Subscribe(trigger);
        else SystemTextScale.Shared.Unsubscribe(trigger);
        trigger.Evaluate();
    }

    private static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((SaContentWidthTrigger)d).Evaluate();

    private void Evaluate() =>
        SetActive(Matches(Width, MinWidth, MaxWidth, ScalesWithText, ScalesWithText ? SystemTextScale.Shared.Scale : 1));
}
