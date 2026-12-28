using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ServerMonitor.App.Views;

/// <summary>Measures the labels of the History range items for HistoryRangeLayout.</summary>
internal static class HistoryRangeLabels
{
    /// <summary>
    /// The one-line width of each item's label in Medium (the checked weight), or null while an item has no template yet.
    /// </summary>
    internal static double[]? Widths(IEnumerable<RadioButton> items)
    {
        var labels = items.Select(FindLabel).ToArray();
        return labels.Contains(null) ? null : labels.Select(label => MediumWidth(label!)).ToArray();
    }

    private static TextBlock? FindLabel(DependencyObject node)
    {
        if (node is TextBlock label) return label;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            if (FindLabel(VisualTreeHelper.GetChild(node, i)) is { } found) return found;
        }

        return null;
    }

    // The label's own weight is restored after, like the theme labels in Settings.
    private static double MediumWidth(TextBlock label)
    {
        var local = label.ReadLocalValue(TextBlock.FontWeightProperty);
        label.FontWeight = Microsoft.UI.Text.FontWeights.Medium;
        try
        {
            label.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            return label.DesiredSize.Width;
        }
        finally
        {
            if (local == DependencyProperty.UnsetValue) label.ClearValue(TextBlock.FontWeightProperty);
            else label.SetValue(TextBlock.FontWeightProperty, local);
            label.InvalidateMeasure();
        }
    }
}
