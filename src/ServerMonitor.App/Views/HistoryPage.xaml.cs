using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ServerMonitor.App.Services;
using ServerMonitor.App.ViewModels;

namespace ServerMonitor.App.Views;

public sealed partial class HistoryPage : Page, ServerMonitor.App.Services.IHistoryView, IDisposable, ITextScaleListener
{
    public HistoryPage(HistoryViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = viewModel;
        SizeChanged += (_, _) => UpdateRangeTrackWidth();
        PageRoot.RegisterPropertyChangedCallback(Grid.PaddingProperty, (_, _) => UpdateRangeTrackWidth());
        Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => ShellPageFocus.FocusHeading(this));
        // SVA-73: the range labels grow with the Windows text size, so the track is sized again when it changes.
        Loaded += (_, _) =>
        {
            SystemTextScale.Shared.Subscribe(this);
            UpdateRangeTrackWidth();
        };
        Unloaded += (_, _) => SystemTextScale.Shared.Unsubscribe(this);
        Unloaded += (_, _) => ViewModel.Dispose();
    }

    /// <summary>
    /// The range track: Figma 436 at 100 % (8 padding + 4 x 4 gaps + 5 items of 16 + 50.4 + 16). SVA-73: only the
    /// 50.4 of each item's text grows with the Windows text size, so the labels keep their room instead of running past
    /// their item; never wider than the content.
    /// </summary>
    internal static double RangeTrackWidth(double usableWidth, double textScale) =>
        Math.Min(184 + 252 * TextScaleSource.Normalize(textScale), Math.Max(0, usableWidth));

    void ITextScaleListener.OnTextScaleChanged(double scale) => UpdateRangeTrackWidth();

    /// <summary>
    /// SVA-73: the 16 of side padding each range item has at 100 % (Figma) goes down to 12 above 100 % and to 4 from
    /// 200 %, so the longest label ("30 days") keeps whole inside its item when the track is held to a narrow content
    /// width at 225 %. The labels are centred, so the smaller padding only shows where a label fills its item.
    /// </summary>
    internal static double RangeItemSidePadding(double textScale) => TextScaleSource.Normalize(textScale) switch
    {
        >= 2 => 4,
        > 1 => 12,
        _ => 16,
    };

    private void UpdateRangeTrackWidth()
    {
        var scale = SystemTextScale.Shared.Scale;
        RangeTrack.Width = RangeTrackWidth(ActualWidth - PageRoot.Padding.Left - PageRoot.Padding.Right, scale);
        var side = RangeItemSidePadding(scale);
        foreach (var item in RangeItems.Children.OfType<RadioButton>())
            item.Padding = new Thickness(side, item.Padding.Top, side, item.Padding.Bottom);
    }

    public HistoryViewModel ViewModel { get; }

    /// <summary>Binds the page to a server and kicks off the initial history load.</summary>
    public void Load(Guid serverId, string serverName) => ViewModel.Load(serverId, serverName);

    public void Load(Guid? serverId, string serverName, bool fromDetail) => ViewModel.Load(serverId, serverName, fromDetail);

    public void LoadSidebar(Guid? lastDetailServer) => _ = ViewModel.LoadSidebarAsync(lastDetailServer);

    public void Dispose() => ViewModel.Dispose();

    // Beacon L1: the CTA disappears once it worked; focus goes to what it changed (the range, now "30 days"), not to the top.
    private void OnViewLast30DaysClick(object sender, RoutedEventArgs e) => FocusAfterAction.MoveTo((Control)sender, RangeLast30Days);
}
