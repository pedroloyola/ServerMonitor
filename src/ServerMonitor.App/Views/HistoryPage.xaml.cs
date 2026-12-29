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
        SizeRangeItems(scale, side);
    }

    // The range labels' widths and the text scale they were measured at (NaN: not measured yet).
    private double[] _rangeLabels = [];
    private double _rangeLabelsScale = double.NaN;
    private bool _rangeLabelsQueued;

    /// <summary>
    /// The items' widths in the track (HistoryRangeLayout): equal, or by label when a large text does not fit equal ones.
    /// The labels are measured once per text scale, never on a selection or a size change.
    /// </summary>
    private void SizeRangeItems(double scale, double sidePadding)
    {
        if (scale != _rangeLabelsScale)
        {
            QueueRangeLabels();
            return;
        }

        var widths = HistoryRangeLayout.ItemWidths(
            RangeTrack.Width - HistoryRangeLayout.TrackPaddingAndGaps, _rangeLabels, sidePadding, scale);
        var items = RangeItems.Children.OfType<RadioButton>().ToArray();
        for (var i = 0; i < items.Length; i++)
        {
            // An item sized by its label may be narrower than the design's minimum for an equal one.
            items[i].MinWidth = widths is null ? RangeItemMinWidth : 0;
            RangeItems.ColumnDefinitions[i].Width = new GridLength(widths is null ? 1 : widths[i], GridUnitType.Star);
        }
    }

    /// <summary>The design's minimum width of a range item (HistoryPage.xaml).</summary>
    private const double RangeItemMinWidth = 74;

    // On the next turn at Low priority: the items have their template and the labels are at the new text scale by then.
    private void QueueRangeLabels()
    {
        if (_rangeLabelsQueued) return;
        _rangeLabelsQueued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _rangeLabelsQueued = false;
            if (HistoryRangeLabels.Widths(RangeItems.Children.OfType<RadioButton>()) is not { } widths) return; // Loaded asks again

            _rangeLabels = widths;
            _rangeLabelsScale = SystemTextScale.Shared.Scale;
            UpdateRangeTrackWidth();
        });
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
