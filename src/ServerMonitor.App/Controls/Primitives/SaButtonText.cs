using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ServerMonitor.App.Controls.Primitives;

/// <summary>
/// SVA-73: <c>SaButtonText.Wraps</c> lets the text of a button with a plain string label wrap at word boundaries when
/// it is wider than the button may be, instead of running past it. It sets TextWrapping on the template's content
/// presenter (named "ContentPresenter" in every Sa button template) once the template is applied. The button itself
/// takes <c>Height="NaN"</c> and its Figma height as <c>MinHeight</c>, so it keeps that height while the label fits on
/// one line (every case at 100 %) and grows only when it wraps.
/// </summary>
public static class SaButtonText
{
    public static readonly DependencyProperty WrapsProperty = DependencyProperty.RegisterAttached(
        "Wraps", typeof(bool), typeof(SaButtonText), new PropertyMetadata(false, OnWrapsChanged));

    private static readonly DependencyProperty TemplateCallbackTokenProperty = DependencyProperty.RegisterAttached(
        "TemplateCallbackToken", typeof(long), typeof(SaButtonText), new PropertyMetadata(-1L));

    public static bool GetWraps(DependencyObject element) => (bool)element.GetValue(WrapsProperty);

    public static void SetWraps(DependencyObject element, bool value) => element.SetValue(WrapsProperty, value);

    private static void OnWrapsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Button button) return;
        button.Loaded -= OnLoaded;
        var token = (long)button.GetValue(TemplateCallbackTokenProperty);
        if (token >= 0)
        {
            button.UnregisterPropertyChangedCallback(Control.TemplateProperty, token);
            button.ClearValue(TemplateCallbackTokenProperty);
        }

        if (e.NewValue is true)
        {
            button.Loaded += OnLoaded;
            // A new style (the onboarding's last step) brings a new template, so a new presenter.
            button.SetValue(TemplateCallbackTokenProperty, button.RegisterPropertyChangedCallback(Control.TemplateProperty, (sender, _) => Apply((Button)sender)));
            if (button.IsLoaded) Apply(button);
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs e) => Apply((Button)sender);

    private static void Apply(Button button)
    {
        button.ApplyTemplate();
        if (Find(button) is { } presenter) presenter.TextWrapping = TextWrapping.WrapWholeWords;
    }

    private static ContentPresenter? Find(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ContentPresenter { Name: "ContentPresenter" } presenter) return presenter;
            if (Find(child) is { } found) return found;
        }

        return null;
    }
}
