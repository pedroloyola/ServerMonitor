using Microsoft.UI.Xaml.Controls;
using ServerMonitor.App.Services;
using ServerMonitor.App.ViewModels;

namespace ServerMonitor.App.Views;

/// <summary>
/// UI.5 §4: "Dados e servidores", the second Settings sub-page. A singleton like <see cref="SettingsPage"/>, sharing the
/// same singleton view models (the backup status, including a restore in progress, lives there and survives moving
/// between the two pages). Code-behind is view logic only: bringing sections into view.
/// </summary>
public sealed partial class SettingsDataPage : Page, ISettingsNavigationTarget
{
    private readonly ThirdPartyLicensesDialogService _thirdPartyLicenses;

    public SettingsDataPage(
        SettingsViewModel viewModel, BackupRestoreViewModel backup, DashboardViewModel discovery,
        ThirdPartyLicensesDialogService thirdPartyLicenses)
    {
        _thirdPartyLicenses = thirdPartyLicenses;
        // Set before InitializeComponent: the Backup and local-network sections bind with x:Bind.
        Backup = backup;
        Discovery = discovery;
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = ViewModel;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>
    /// Beacon C2 R2-M1: the button that started a history dialog takes focus again when it ends (after the command has
    /// re-enabled it); "Limpar histórico" when a successful reset hid "Repor histórico".
    /// </summary>
    internal static Microsoft.UI.Xaml.Controls.Control FocusTargetFor(
        HistoryAction action, Microsoft.UI.Xaml.Controls.Control reset, Microsoft.UI.Xaml.Controls.Control clear) =>
        action == HistoryAction.Reset && reset.Visibility == Microsoft.UI.Xaml.Visibility.Visible ? reset : clear;

    private void OnHistoryFocusRequested(object? sender, HistoryAction action) =>
        DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            FocusTargetFor(action, ResetHistoryButton, ClearHistoryButton).Focus(Microsoft.UI.Xaml.FocusState.Programmatic));

    /// <summary>
    /// REL.0D O-7 R1 (Prism M-1): "Parar" collapses with the searching row; focus goes to "Procurar", which the ended
    /// search has re-enabled by then (Low priority: after the state change and the layout pass).
    /// </summary>
    private void OnLocalNetworkStopFocusRequested(object? sender, EventArgs e) =>
        DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            LocalNetworkSearchButton.Focus(Microsoft.UI.Xaml.FocusState.Programmatic));

    /// <summary>SVA-14 (L-4): the search ended by itself or could not start - say the end caption shown below "Procurar".</summary>
    private void OnLocalNetworkSearchEnded(object? sender, DiscoverySearchEnd end) =>
        LocalNetworkSearchEndAnnouncement.AnnounceAfterLayout(
            LocalNetworkSearchEndAnnouncement.CaptionFor(end, LocalNetworkNothingFound, LocalNetworkTimeLimit, LocalNetworkFailed));

    public SettingsViewModel ViewModel { get; }

    /// <summary>Backs the Backup and restore section (M14.6).</summary>
    public BackupRestoreViewModel Backup { get; }

    /// <summary>
    /// REL.0D: backs "Procurar na rede local". The overview's singleton owns the one start command, the suggestions and
    /// their Add/Ignore, so this entry and the empty overview are the same search, never a second discovery path.
    /// </summary>
    public DashboardViewModel Discovery { get; }

    /// <summary>Cortex #6: navigated to while already shown (no Loaded) — honour a pending About request now.</summary>
    public void OnNavigatedToAgain() => BringRequestedSectionIntoView();

    /// <summary>Cortex B1 M-1: Loaded has run (the request can be honoured now); before that, Loaded consumes it.</summary>
    public bool IsReadyForSectionRequest => IsLoaded;

    private async void OnLoaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        BringRequestedSectionIntoView();
        Backup.PropertyChanged -= OnBackupPropertyChanged;
        Backup.PropertyChanged += OnBackupPropertyChanged;
        ViewModel.HistoryFocusRequested -= OnHistoryFocusRequested;
        ViewModel.HistoryFocusRequested += OnHistoryFocusRequested;
        Discovery.LocalNetworkSearchStopFocusRequested -= OnLocalNetworkStopFocusRequested;
        Discovery.LocalNetworkSearchStopFocusRequested += OnLocalNetworkStopFocusRequested;
        Discovery.LocalNetworkSearchEnded -= OnLocalNetworkSearchEnded;
        Discovery.LocalNetworkSearchEnded += OnLocalNetworkSearchEnded;
        await ViewModel.LoadAsync();
    }

    private void OnUnloaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        Backup.PropertyChanged -= OnBackupPropertyChanged;
        ViewModel.HistoryFocusRequested -= OnHistoryFocusRequested;
        Discovery.LocalNetworkSearchStopFocusRequested -= OnLocalNetworkStopFocusRequested;
        Discovery.LocalNetworkSearchEnded -= OnLocalNetworkSearchEnded;
        ViewModel.NotifyDataNavigatedFrom(); // Boss fix round 2 decision 2: the toast never outlives the visit
    }

    private void BringRequestedSectionIntoView()
    {
        ViewModel.NotifyDataNavigatedTo();
        if (ViewModel.IsAboutSectionRequested)
        {
            // H-UI5-4 / Beacon C1 M4: the About card is brought into view AND focused (its action, "Ver no GitHub"), so the
            // next Tab continues from there - cold (Loaded) and warm (already shown). After the layout pass: realized.
            AboutSection.StartBringIntoView();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                GitHubButton.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
                AboutSection.StartBringIntoView();
            });
        }
        else
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => ShellPageFocus.FocusHeading(this));
        }
    }

    /// <summary>The project page (the same URI the About section always opened).</summary>
    internal static readonly Uri GitHubUri = new("https://github.com/pedroloyola/ServerMonitor");

    private async void OnGitHubClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e) =>
        await Windows.System.Launcher.LaunchUriAsync(GitHubUri);

    /// <summary>
    /// SVA-40: "Licenças de terceiros". The service never throws and ignores a second click while the dialog is open;
    /// when it closes, focus returns to the button that opened it (Low priority: after the dialog has left).
    /// </summary>
    private async void OnThirdPartyLicensesClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        await _thirdPartyLicenses.ShowAsync();
        DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            ThirdPartyLicensesButton.Focus(Microsoft.UI.Xaml.FocusState.Programmatic));
    }

    private void OnToastCloseRequested(object? sender, EventArgs e) => ViewModel.DismissToastCommand.Execute(null);

    // The outcome of a backup or restore appears below the buttons: bring it into view so it is never reported
    // off-screen (unchanged from the single Settings page, M14.6).
    private void OnBackupPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BackupRestoreViewModel.IsStatusOpen) or nameof(BackupRestoreViewModel.CanStart)
            && Backup.IsStatusOpen)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                BackupStatusBar.UpdateLayout();
                BackupStatusBar.StartBringIntoView();
            });
        }
    }
}
