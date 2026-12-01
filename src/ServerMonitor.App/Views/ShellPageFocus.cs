using ServerMonitor.App.Controls.Primitives;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
namespace ServerMonitor.App.Views;
/// <summary>One shell policy: keyboard sidebar activation keeps focus; content entry targets H1 unless a return slot wins.</summary>
public static class ShellPageFocus
{
    public static readonly DependencyProperty KeepSidebarProperty = DependencyProperty.RegisterAttached("KeepSidebar",typeof(bool),typeof(ShellPageFocus),new PropertyMetadata(false));
    public static bool GetKeepSidebar(Page page) => (bool)page.GetValue(KeepSidebarProperty);
    public static void SetKeepSidebar(Page page,bool value) => page.SetValue(KeepSidebarProperty,value);
    public static void FocusHeading(Page page, bool force = false)
    {
        if (!force && GetKeepSidebar(page)) return;
        if (page.XamlRoot?.Content is FrameworkElement root && root.FindName("ModalOverlayHost") is Panel { IsHitTestVisible: true }) return;
        var found = FindHeading(page);
        // A page that draws its own heading (ServerPageHeading.OwnedByPage) marks a plain element, usually a TextBlock, as
        // its level 1 heading. Plain text takes no focus, so it goes into a host in place, once, like every shell heading.
        if (found is not null and not SaHeadingHost) found = SaHeadingHost.Wrap(found) ?? found;
        if (found is SaHeadingHost heading) heading.FocusHeading();
    }
    public static FrameworkElement? FindHeading(DependencyObject root)
    {
        if (root is FrameworkElement element && AutomationProperties.GetHeadingLevel(element) == AutomationHeadingLevel.Level1) return element;
        for (var i=0; i<VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindHeading(VisualTreeHelper.GetChild(root,i)) is { } found) return found;
        return null;
    }
}
