using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ServerMonitor.App.Controls.Primitives;

/// <summary>A native content-control focus target around a plain, non-selectable heading.</summary>
public sealed class SaHeadingHost : ContentControl
{
    public SaHeadingHost()
    {
        DefaultStyleKey = typeof(ContentControl);
        HorizontalAlignment = HorizontalAlignment.Left;
        HorizontalContentAlignment = HorizontalAlignment.Left;
        UseSystemFocusVisuals = true;
        IsTabStop = false;
        LostFocus += (_, _) => IsTabStop = false;
        Unloaded += (_, _) => IsTabStop = false;
    }

    public bool FocusHeading()
    {
        // Native Control focus requires IsTabStop. Only this programmatic visit enables it;
        // LostFocus removes it from subsequent Tab traversal. The TextBlock is never focused.
        IsTabStop = true;
        var focused = Focus(FocusState.Programmatic);
        if (!focused) IsTabStop = false;
        return focused;
    }

    /// <summary>
    /// Puts a page's own level 1 heading (a plain element, usually a TextBlock) into a host, in its place, so the
    /// programmatic heading focus can land on it. The host takes the heading level, the name and the layout slot (Grid and
    /// Canvas cells, margin, alignment); text goes raw inside it like every other heading. Once wrapped, the host is the level
    /// 1 heading, so a later visit focuses it directly. Null when the parent can't take the host in the heading's place: the
    /// heading then stays as it is, without focus.
    /// </summary>
    internal static SaHeadingHost? Wrap(FrameworkElement heading)
    {
        var parent = heading.Parent;
        // A content control's content may report its template's ContentPresenter, or nothing, as its parent; the slot to take
        // is the control's own Content.
        if (parent is null or ContentPresenter) parent = ContentOwner(heading) ?? parent;
        if (parent is RelativePanel) return null; // its layout names the heading; a host in its place would break it
        Action<SaHeadingHost>? place = parent switch
        {
            Panel panel when panel.Children.Contains(heading) => host =>
            {
                var index = panel.Children.IndexOf(heading);
                panel.Children.RemoveAt(index);
                host.Content = heading;
                panel.Children.Insert(index, host);
            },
            Border border when ReferenceEquals(border.Child, heading) => host =>
            {
                border.Child = null;
                host.Content = heading;
                border.Child = host;
            },
            ContentControl control when ReferenceEquals(control.Content, heading) => host =>
            {
                control.Content = null;
                host.Content = heading;
                control.Content = host;
            },
            _ => null,
        };
        if (place is null) return null;

        var wrapper = new SaHeadingHost { Margin = heading.Margin, VerticalAlignment = heading.VerticalAlignment };
        if (heading.HorizontalAlignment != HorizontalAlignment.Stretch) wrapper.HorizontalAlignment = heading.HorizontalAlignment;
        Grid.SetRow(wrapper, Grid.GetRow(heading));
        Grid.SetColumn(wrapper, Grid.GetColumn(heading));
        Grid.SetRowSpan(wrapper, Grid.GetRowSpan(heading));
        Grid.SetColumnSpan(wrapper, Grid.GetColumnSpan(heading));
        Canvas.SetLeft(wrapper, Canvas.GetLeft(heading));
        Canvas.SetTop(wrapper, Canvas.GetTop(heading));
        Canvas.SetZIndex(wrapper, Canvas.GetZIndex(heading));
        AutomationProperties.SetHeadingLevel(wrapper, AutomationHeadingLevel.Level1);
        AutomationProperties.SetName(wrapper, AutomationProperties.GetName(heading));

        place(wrapper);
        heading.Margin = new Thickness(0);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.None);
        if (heading is TextBlock) AutomationProperties.SetAccessibilityView(heading, AccessibilityView.Raw);
        return wrapper;
    }

    /// <summary>The nearest content control up the visual tree, when the heading is its Content; null otherwise.</summary>
    private static ContentControl? ContentOwner(FrameworkElement heading)
    {
        for (var node = VisualTreeHelper.GetParent(heading); node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ContentControl control) return ReferenceEquals(control.Content, heading) ? control : null;
        }

        return null;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new HeadingPeer(this);

    internal static string NormalizeName(string text) => string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private sealed class HeadingPeer(SaHeadingHost owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override string GetClassNameCore() => nameof(SaHeadingHost);
        protected override string GetNameCore() => NormalizeName((owner.Content as TextBlock)?.Text ?? base.GetNameCore());
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
    }
}
