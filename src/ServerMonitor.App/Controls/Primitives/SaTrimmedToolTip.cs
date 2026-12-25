using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ServerMonitor.App.Controls.Primitives;

/// <summary>
/// SVA-73: a TextBlock that stops at a few lines (MaxLines + CharacterEllipsis) shows its whole text as the tooltip
/// while the cap cuts it, and no tooltip when it fits. For text in templates (recycled list rows), where no control's
/// code-behind can watch it: it follows both the cut (IsTextTrimmedChanged) and the text (a recycled row gets new text
/// while its cut may stay the same). Same rule as SaKeyValueRow and SaListRow (<see cref="SaTrimmedTextRules"/>).
/// </summary>
public static class SaTrimmedToolTip
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(SaTrimmedToolTip), new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty TextCallbackTokenProperty = DependencyProperty.RegisterAttached(
        "TextCallbackToken", typeof(long), typeof(SaTrimmedToolTip), new PropertyMetadata(-1L));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock text)
        {
            return;
        }

        text.IsTextTrimmedChanged -= OnTrimmedChanged;
        var token = (long)text.GetValue(TextCallbackTokenProperty);
        if (token >= 0)
        {
            text.UnregisterPropertyChangedCallback(TextBlock.TextProperty, token);
            text.ClearValue(TextCallbackTokenProperty);
        }

        if (e.NewValue is true)
        {
            text.IsTextTrimmedChanged += OnTrimmedChanged;
            text.SetValue(TextCallbackTokenProperty, text.RegisterPropertyChangedCallback(TextBlock.TextProperty, OnTextChanged));
            Update(text);
        }
        else
        {
            ToolTipService.SetToolTip(text, null);
        }
    }

    private static void OnTrimmedChanged(TextBlock sender, IsTextTrimmedChangedEventArgs args) => Update(sender);

    private static void OnTextChanged(DependencyObject sender, DependencyProperty property) => Update((TextBlock)sender);

    private static void Update(TextBlock text) =>
        ToolTipService.SetToolTip(text, SaTrimmedTextRules.ToolTipFor(text.IsTextTrimmed, text.Text));
}
