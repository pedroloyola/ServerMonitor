using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ServerMonitor.App.Services;

namespace ServerMonitor.App.Controls.Primitives;

/// <summary>
/// SVA-21 PR B. The shared typography's line height, scaled with the Windows text size. Every ramp style sets
/// <c>SaTextScale.LineHeight</c> to its token next to its plain LineHeight setter; this sets the LineHeight of the
/// TextBlock (or of the ContentPresenter of the dialog title) to token x the shared <see cref="SystemTextScale"/> scale
/// (the token itself at 100 %) and updates it when the scale changes. One listener for the whole app, the texts held
/// weakly (<see cref="TextScaleTargets{T}"/>): nothing is subscribed per text and a dropped text is collected. UI thread only, like every DependencyProperty callback.
/// <c>SaTextScale.FixedSlot</c> keeps the token for a text in a fixed-height slot of another screen, where a taller line
/// would be cut (listed in SVA-73): there the text looks exactly as before PR B.
/// </summary>
public static class SaTextScale
{
    public static readonly DependencyProperty LineHeightProperty = DependencyProperty.RegisterAttached(
        "LineHeight", typeof(double), typeof(SaTextScale), new PropertyMetadata(double.NaN, OnChanged));

    public static readonly DependencyProperty FixedSlotProperty = DependencyProperty.RegisterAttached(
        "FixedSlot", typeof(bool), typeof(SaTextScale), new PropertyMetadata(false, OnChanged));

    private static readonly TextScaleTargets<FrameworkElement> Targets = new();
    private static Listener? _listener;

    public static double GetLineHeight(DependencyObject element) => (double)element.GetValue(LineHeightProperty);

    public static void SetLineHeight(DependencyObject element, double value) => element.SetValue(LineHeightProperty, value);

    public static bool GetFixedSlot(DependencyObject element) => (bool)element.GetValue(FixedSlotProperty);

    public static void SetFixedSlot(DependencyObject element, bool value) => element.SetValue(FixedSlotProperty, value);

    private static void OnChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not (TextBlock or ContentPresenter)) return;
        var text = (FrameworkElement)element;
        if (!ScaledLineHeight.IsToken(GetLineHeight(text)))
        {
            // The style that set the token is gone (a Style swap): drop the value this set, never one authored in XAML
            // (a guard test keeps every authored LineHeight on the ramp through this property).
            if (e.Property == LineHeightProperty && ScaledLineHeight.IsToken((double)e.OldValue))
            {
                Targets.Forget(text);
                text.ClearValue(text is TextBlock ? TextBlock.LineHeightProperty : ContentPresenter.LineHeightProperty);
            }

            return;
        }

        var source = SystemTextScale.Shared;
        if (_listener is null)
        {
            _listener = new Listener();
            source.Subscribe(_listener); // Held weakly by the source, strongly by this static field: lives with the app.
        }

        Targets.Track(text);
        Apply(text, source.Scale);
    }

    private static void Apply(FrameworkElement text, double scale)
    {
        var token = GetLineHeight(text);
        if (!ScaledLineHeight.IsToken(token)) return;
        if (text is TextBlock block)
        {
            block.LineHeight = ScaledLineHeight.For(token, scale, block.IsTextScaleFactorEnabled && !GetFixedSlot(block));
        }
        else if (text is ContentPresenter presenter)
        {
            // A presenter has no IsTextScaleFactorEnabled: its text always takes the system scale.
            presenter.LineHeight = ScaledLineHeight.For(token, scale, !GetFixedSlot(presenter));
        }
    }

    // The one listener of the shared source for every ramp text.
    private sealed class Listener : ITextScaleListener
    {
        public void OnTextScaleChanged(double scale)
        {
            foreach (var text in Targets.Snapshot())
            {
                Apply(text, scale);
            }
        }
    }
}
