using Microsoft.Extensions.Logging;
using ServerMonitor.App.Windowing;
using ServerMonitor.App.Services;
using ServerMonitor.Core.Interfaces;

namespace ServerMonitor.App.ViewModels;

/// <summary>
/// Derived first run. Exactly two user actions are remembered on this device, through <see cref="IOnboardingDismissalStore"/>
/// (SVA-66): "Not now" on any step (<see cref="DismissAndRemember"/>) and "Explore first" on step 3 (<see cref="Advance"/>).
/// Every other dismissal (<see cref="Dismiss"/>: navigation away, "Add server" / "Import from SSH", disposal) and
/// activation suppression last for this process only and write nothing.
/// </summary>
public sealed class OnboardingViewModel : ObservableObject, IDisposable
{
    private readonly IServerLoadStatusSource _servers;
    private readonly INavigationService _navigation;
    private bool _dismissed;
    private readonly ActivationLatch _activation;
    private readonly ILogger<OnboardingViewModel> _logger;
    private readonly IOnboardingDismissalStore _dismissalStore;
    private bool _remembered;
    private bool _normalStart;
    private bool _windowShown;
    private bool _standard = true;
    private bool _visible;
    private int _step = 1;

    public OnboardingViewModel(IServerLoadStatusSource servers, INavigationService navigation, OnboardingActions actions,
        ActivationLatch activation, IOnboardingDismissalStore dismissalStore, ILogger<OnboardingViewModel> logger)
    {
        _dismissalStore = dismissalStore;
        _servers = servers;
        _navigation = navigation;
        _activation = activation;
        _logger = logger;
        _navigation.Navigated += OnNavigated;
        AddServerCommand = new AsyncRelayCommand(() => FinishAsync(actions.AddServerCommand));
        ImportFromSshCommand = new AsyncRelayCommand(() => FinishAsync(actions.ImportFromSshCommand));
    }

    public bool IsVisible { get => _visible; private set => SetProperty(ref _visible, value); }
    public int Step { get => _step; private set => SetProperty(ref _step, value); }
    public ServerLoadStatus? LoadStatus { get; private set; }
    public bool IsConfigurationUnavailable => LoadStatus == ServerLoadStatus.Unavailable;
    public AsyncRelayCommand AddServerCommand { get; }
    public AsyncRelayCommand ImportFromSshCommand { get; }

    public async Task OnMainWindowShownAsync(bool normalStart)
    {
        _windowShown = true;
        _normalStart = normalStart;
        // SVA-66: the remembered choice is read off the UI thread, alongside the diagnosis. LoadStatus is published only
        // once both are known, so no visibility decision (this one, a window-mode change or a navigation meanwhile)
        // can show the welcome screen and then hide it again.
        var remembered = Task.Run(_dismissalStore.ReadDismissed);
        ServerLoadStatus status;
        try
        {
            status = await _servers.GetLoadStatusAsync();
        }
        catch (Exception exception)
        {
            status = ServerLoadStatus.Unavailable;
            _logger.LogWarning("Onboarding configuration diagnosis failed. Type: {Type}.", exception.GetType().Name);
        }
        try
        {
            if (await remembered) _remembered = true;
        }
        catch (Exception exception)
        {
            // The store never throws for I/O; anything else still reads as not dismissed and never stops the start.
            _logger.LogWarning("Onboarding dismissal could not be read. Type: {Type}.", exception.GetType().Name);
        }
        LoadStatus = status;
        OnPropertyChanged(nameof(LoadStatus));
        OnPropertyChanged(nameof(IsConfigurationUnavailable));
        UpdateVisibility();
    }

    private void UpdateVisibility() => IsVisible = _normalStart && _standard && !_activation.IsRecorded && !_dismissed && !_remembered
        && _navigation.CurrentDestination == NavigationDestination.Overview && LoadStatus == ServerLoadStatus.NotFound;

    public void SetWindowMode(WindowMode mode)
    {
        _standard = mode == WindowMode.Standard;
        UpdateVisibility();
    }

    private void OnNavigated(object? sender, EventArgs args)
    {
        if (_windowShown && _navigation.CurrentDestination != NavigationDestination.Overview) Dismiss();
    }

    public void Dispose()
    {
        _navigation.Navigated -= OnNavigated;
        Dismiss();
    }

    public void RecordActivation() => _activation.Record();
    public void SuppressForActivation() { _activation.Record(); IsVisible = false; }
    public void Next() { if (IsVisible && Step < 3) Step++; }

    /// <summary>The primary button: "Start" and "Continue" go to the next step; "Explore first" (step 3) is remembered.</summary>
    public void Advance() { if (Step == 3) DismissAndRemember(); else Next(); }
    public void Back() { if (IsVisible && Step > 1) Step--; }
    public void Dismiss() { _dismissed = true; IsVisible = false; }

    /// <summary>
    /// SVA-66: "Not now" (and, through <see cref="Advance"/>, "Explore first") - dismissed for this process and
    /// remembered on this device. Ignored unless the welcome screen is showing. A failed write is logged (type only);
    /// the screen still closes for this session.
    /// </summary>
    public void DismissAndRemember()
    {
        if (!IsVisible) return;
        Dismiss();
        try
        {
            _dismissalStore.TryWriteDismissed();
        }
        catch (Exception exception)
        {
            _logger.LogWarning("Onboarding dismissal could not be saved. Type: {Type}.", exception.GetType().Name);
        }
    }

    private async Task FinishAsync(System.Windows.Input.ICommand command)
    {
        if (!IsVisible || Step != 3) return;
        Dismiss();
        _navigation.GoToDashboard();
        // UI.7 B-5: the editor is a page now; it opens over the Visão geral as its origin (no modal whose return focus had
        // to be prepared first - PreparingEditor is retired with its contract).
        if (command is AsyncRelayCommand asyncCommand) await asyncCommand.ExecuteAsync();
        else if (command.CanExecute(null)) command.Execute(null);
    }
}
