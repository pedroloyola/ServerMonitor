using Microsoft.Extensions.Logging;
using System.ComponentModel;
using ServerMonitor.App.Controls.Primitives;
using ServerMonitor.App.Views;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using ServerMonitor.App.Services;
using ServerMonitor.App.ViewModels;
using ServerMonitor.App.Windowing;
using Windows.Graphics;

namespace ServerMonitor.App;

public sealed partial class MainWindow : Window
{
    private readonly INavigationService _navigationService;
    public ShellViewModel Shell { get; }
    public OnboardingViewModel Onboarding { get; }
    /// <summary>The compact chrome's view model ("Expandir", always-on-top, the Compact exits).</summary>
    public WindowModeViewModel ModeView { get; }
    private readonly WindowCloseCoordinator _closeCoordinator;
    private readonly IApplicationWindowController _windowController;
    private readonly AppWindowPlacementAdapter _placementAdapter;
    private readonly IWindowModeCoordinator _modeCoordinator;
    private readonly DashboardViewModel _dashboardViewModel;
    private readonly TrayService _trayService;
    private readonly BackupRestoreViewModel _backupRestore;
    private readonly ILogger<MainWindow> _logger;
    private readonly DispatcherQueueTimer _persistTimer;
    private bool _isEnforcingSize;
    private bool _usesOpaqueFallback;
    // Prism c1 P-2: how the user last drove the window (a keyboard entry shows the focus ring, anything else does not).
    private bool _lastInputWasKeyboard;
    private readonly Microsoft.UI.Xaml.Input.KeyEventHandler _keyInputObserver;
    private readonly Microsoft.UI.Xaml.Input.PointerEventHandler _pointerInputObserver;
    private FocusState _compactEntryFocusState;
    private readonly CompactEntryFocusWait _compactEntryWait;
    private bool _isWindowActive;

    public MainWindow(
        INavigationService navigationService,
        ShellViewModel shell,
        OnboardingViewModel onboarding,
        IThemeService themeService,
        IWindowContext windowContext,
        ILocalizationService localizationService,
        IApplicationWindowController windowController,
        AppWindowPlacementAdapter placementAdapter,
        IWindowModeCoordinator modeCoordinator,
        WindowModeViewModel windowModeViewModel,
        DashboardViewModel dashboardViewModel,
        CompactPresentationViewModel compactPresentation,
        TrayService trayService,
        WindowCloseCoordinator closeCoordinator,
        BackupRestoreViewModel backupRestore,
        ILogger<MainWindow> logger)
    {
        ModeView = windowModeViewModel;
        InitializeComponent();
        _navigationService = navigationService;
        Shell = shell;
        Onboarding = onboarding;
        Sidebar.DataContext = shell;
        AddReturnHeader(localizationService);
        FirstRunView.Localization = localizationService;
        FirstRunView.DataContext = onboarding;
        Onboarding.PropertyChanged += OnOnboardingChanged;
        _navigationService.Navigated += OnShellNavigated;
        StandardRoot.SizeChanged += OnStandardSizeChanged;
        RootLayout.KeyDown += OnShellKeyDown;
        _keyInputObserver = (_, _) => _lastInputWasKeyboard = true;
        _pointerInputObserver = (_, _) => _lastInputWasKeyboard = false;
        RootLayout.AddHandler(UIElement.KeyDownEvent, _keyInputObserver, handledEventsToo: true);
        RootLayout.AddHandler(UIElement.PointerPressedEvent, _pointerInputObserver, handledEventsToo: true);
        _windowController = windowController;
        _placementAdapter = placementAdapter;
        _modeCoordinator = modeCoordinator;
        _dashboardViewModel = dashboardViewModel;
        _trayService = trayService;
        _closeCoordinator = closeCoordinator;
        _backupRestore = backupRestore;
        _logger = logger;
        Title = localizationService.GetString("AppWindowTitle");

        themeService.Attach(RootLayout);
        windowContext.Attach(this, RootLayout, ModalOverlayHost);
        windowController.Attach(this);
        _placementAdapter.Attach(this);
        navigationService.Initialize(ContentFrame);

        // UI.8: the Compact body is a view over the one dashboard's cards (CompactPresentationViewModel) and hands every
        // exit to the window-mode VM; both presentations show the same live state.
        CompactShellView.Initialize(compactPresentation, windowModeViewModel);
        _compactEntryWait = new CompactEntryFocusWait(
            handler => CompactShellView.LayoutUpdated += handler,
            handler => CompactShellView.LayoutUpdated -= handler,
            TryCompactEntryFocus,
            // Beacon c2 B-6: the next pass is requested at Low priority, AFTER the pending work (rows' Loaded included) -
            // an immediate InvalidateMeasure burned the eight passes before the first row had loaded (measured at launch).
            () => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, CompactShellView.InvalidateMeasure));
        CompactRoot.SizeChanged += OnCompactSizeChanged;

        _persistTimer = DispatcherQueue.CreateTimer();
        _persistTimer.Interval = TimeSpan.FromMilliseconds(700);
        _persistTimer.IsRepeating = false;
        _persistTimer.Tick += OnPersistTimerTick;

        _modeCoordinator.ModeChanged += OnWindowModeChanged;

        ConfigureWindow();
        // Apply the persisted mode and geometry now that the window and its displays are available.
        _modeCoordinator.Initialize();
        RootLayout.Loaded += OnRootLayoutLoaded;
    }

    private void ConfigureWindow()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(ShellDragRegion);

        ApplyWindowIcon();

        AppWindow.Changed += OnAppWindowChanged;
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        RootLayout.ActualThemeChanged += OnActualThemeChanged;
        AppWindow.Closing += OnAppWindowClosing;
        Closed += OnWindowClosed;
        Activated += OnWindowActivated;
        UpdateCaptionButtonColors();

        try
        {
            SystemBackdrop = new Microsoft.UI.Xaml.Media.DesktopAcrylicBackdrop();
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Desktop Acrylic is unavailable; the opaque fallback will be used.");
            _usesOpaqueFallback = true;
            ApplyShellBackground();
        }
    }

    /// <summary>
    /// Sets the official ServerAlyzer icon on the window's title bar and Alt-Tab entry via
    /// <see cref="AppWindow.SetIcon(string)"/> (no P/Invoke). This is the window-scoped counterpart
    /// to the manifest visual assets that drive the taskbar and Start on a packaged run; together
    /// they keep every Windows surface on the same brand identity (M12). A missing/locked icon file
    /// must never prevent the window from opening, so failures are logged and swallowed.
    /// </summary>
    private void ApplyWindowIcon()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Images", "ServerAlyzer.ico");
        try
        {
            AppWindow.SetIcon(iconPath);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not set the window icon from {IconPath}.", iconPath);
        }
    }

    private void UpdateCaptionButtonColors()
    {
        var isLight = RootLayout.ActualTheme == ElementTheme.Light;
        AppWindow.TitleBar.ButtonForegroundColor = isLight ? Colors.Black : Colors.White;
        AppWindow.TitleBar.ButtonInactiveForegroundColor = isLight ? Colors.DimGray : Colors.LightGray;
    }

    /// <summary>
    /// UI.11 F06 (Prism §4.3 page-enter, Cortex §5). Navigation sets Frame.Content directly (no Frame.Navigate, PH-3), and
    /// the Frame's ContentTransitions fire on that content change: a neutral system entrance - a short rise, NO lateral
    /// offset (the sidebar destinations have no spatial order). Entrance only; the old page is gone at once, as today. The
    /// theme remount sets page.Content, not Frame.Content, so it does not replay (spike S-4). Cleared with Reduced Motion.
    /// </summary>
    private void ApplyPageEntrance()
    {
        ContentFrame.ContentTransitions = Services.Motion.MotionPolicy.IsReduced
            ? null
            : new Microsoft.UI.Xaml.Media.Animation.TransitionCollection
            {
                new Microsoft.UI.Xaml.Media.Animation.EntranceThemeTransition
                {
                    FromHorizontalOffset = 0,
                    FromVerticalOffset = PageEntranceRise,
                    IsStaggeringEnabled = false
                }
            };
    }

    /// <summary>The page entrance's rise in DIP (Prism §3 F06: fade with a 12 px rise, system timing).</summary>
    internal const double PageEntranceRise = 12;

    private void OnReducedMotionChanged(object? sender, EventArgs e) => ApplyPageEntrance();

    private async void OnRootLayoutLoaded(object sender, RoutedEventArgs e)
    {
        RootLayout.Loaded -= OnRootLayoutLoaded;
        // UI.11 F06: page entrance on navigation - armed only AFTER the startup page is up (nothing animates at launch).
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            // Cortex R-2: a window closed before this runs must not subscribe to the process-wide source (leak).
            if (_closed)
            {
                return;
            }

            Services.Motion.MotionPolicy.Source.Changed += OnReducedMotionChanged;
            ApplyPageEntrance();
        });
        // The XamlRoot (and its rasterization scale) is available now; recompute the compact caption
        // reserve on every DPI/scale change so the custom controls stay clear of the native buttons.
        if (RootLayout.XamlRoot is { } xamlRoot)
        {
            xamlRoot.Changed += OnXamlRootChanged;
        }

        UpdateCompactCaptionClearance();
        UpdateCompactTitleLayout();

        // Keep the standard dashboard navigated and its data loaded regardless of the starting mode,
        // so expanding from a cold compact start shows populated cards immediately.
#if DEBUG
        if (Qa.QaShellStartup.Present(Environment.GetCommandLineArgs(), Qa.QaShellStartup.StartFlag))
        {
            Onboarding.SuppressForActivation();
            await Qa.QaShellStartup.ApplyStartAsync(Environment.GetCommandLineArgs(), _navigationService, _dashboardViewModel);
        }
#endif
        var normalStart = OnboardingStartup.IsNormalStart(_navigationService.CurrentDestination, Program.LaunchMode);
        _startingOverview = _navigationService.CurrentDestination is null;
        _navigationService.EnsureInitialNavigation();
        _startingOverview = false;
        if (_modeCoordinator.CurrentMode == WindowMode.Compact)
        {
            _ = _dashboardViewModel.LoadAsync();
        }

        // M14.6: what startup recovery did with an interrupted restore, once per process. It waits for
        // the first window because the notice needs a XamlRoot; a headless start shows it here later.
        _ = _backupRestore.ShowStartupRecoveryOnceAsync();
        Onboarding.SetWindowMode(_modeCoordinator.CurrentMode);
        // The task observes and logs diagnosis failures; it cannot delay the earlier startup work.
        _ = Onboarding.OnMainWindowShownAsync(normalStart);
        // Prism c1 P-2: a launch straight into Compact puts focus where a mode change would - without a ring - instead of
        // leaving WinUI's first-tab-stop default ("Expandir", drawn with a keyboard ring).
        if (_modeCoordinator.CurrentMode == WindowMode.Compact)
        {
            BeginCompactEntryFocus(CompactEntryFocus.StateFor(enteredByKeyboard: false));
        }

#if DEBUG
        // SVA-21 PR 0, SVA-73: measures the harness's screens at two widths, writes its report and exits the process. Last,
        // so every harness (with or without --qa-start) has finished its own startup first.
        if (Qa.QaLayoutProbe.IsRequested())
        {
            _ = Qa.QaLayoutProbe.RunAndExitAsync(this, _navigationService, _dashboardViewModel);
        }
#endif
    }

    // UI.11 R-2: set first in OnWindowClosed; the deferred page-entrance setup never subscribes a closed window.
    private bool _closed;

    private void OnWindowModeChanged(object? sender, WindowMode mode)
    {
        Onboarding.SetWindowMode(mode);
        ApplyShellBackground();
        if (mode == WindowMode.Compact)
        {
            StandardRoot.Visibility = Visibility.Collapsed;
            CompactRoot.Visibility = Visibility.Visible;

            SetTitleBar(CompactDragRegion);
            // The presenter's caption set is now the compact one (maximize disabled); size the
            // reserve to whatever the system actually reserves at the current DPI.
            UpdateCompactCaptionClearance();
            UpdateCompactTitleLayout();
        }
        else
        {
            CompactRoot.Visibility = Visibility.Collapsed;
            StandardRoot.Visibility = Visibility.Visible;
            SetTitleBar(ShellDragRegion);
        }

        UpdateCaptionButtonColors();
        FocusAfterModeChange(mode);
    }

    /// <summary>
    /// UI.8 RC-8 (deterministic, documented): entering Compact focuses the first server row, else the state block's real
    /// action, else "Expandir"; leaving it focuses the current page's heading (never the window root, UI.6 section 184).
    /// Keyboard focus only moves when the window already had it - a background mode change never steals focus.
    /// </summary>
    private void FocusAfterModeChange(WindowMode mode)
    {
        // Atlas c1 A-3: leaving Compact always disarms a pending entry wait - also when the window is not the active one.
        if (mode != WindowMode.Compact)
        {
            EndCompactEntryFocus();
        }

        // Never steal focus: only while this window is the active one. (c1: GetFocusedElement is already null here when the
        // element that triggered the switch - the header button, "Entrar" - has just been collapsed with the Standard root.)
        if (!_isWindowActive)
        {
            return;
        }

        if (mode == WindowMode.Compact)
        {
            BeginCompactEntryFocus(CompactEntryFocus.StateFor(_lastInputWasKeyboard));
            return;
        }

        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (ContentFrame.Content is Microsoft.UI.Xaml.Controls.Page page && !Onboarding.IsVisible)
            {
                ShellPageFocus.FocusHeading(page, force: true);
            }
        });
    }

    /// <summary>
    /// Prism c1 P-2: focuses the Compact entry target (CompactEntryFocus) once it is laid out. If the first row or the
    /// state action exists but is not realized yet, waits for the next layout pass of the compact body (one-shot
    /// LayoutUpdated, a bounded pass count - never a timer) instead of falling back to "Expandir" too early.
    /// </summary>
    private void BeginCompactEntryFocus(FocusState state)
    {
        _compactEntryFocusState = state;
        _compactEntryWait.Begin();
    }

    private void EndCompactEntryFocus() => _compactEntryWait.End();

    /// <summary>True when focus was placed (or there is nothing left to wait for).</summary>
    private bool TryCompactEntryFocus(int layoutPasses)
    {
        var presentation = CompactShellView.Presentation;
        var repeater = CompactShellView.Repeater;
        var hasRows = presentation?.ShowsList == true && repeater.ItemsSourceView is { Count: > 0 };
        // Beacon c2 B-6: the first VISIBLE row (the user's scroll position is kept), never row 1 by index.
        var visibleRow = hasRows ? CompactShellView.FirstVisibleRow() : null;
        var action = presentation is null ? null : CompactShellView.StateActionFor(presentation);
        var target = CompactEntryFocus.Decide(
            hasRows,
            visibleRow is not null,
            action is not null,
            action is { IsLoaded: true, Visibility: Visibility.Visible } && action.ActualWidth > 0,
            layoutPasses);
        switch (target)
        {
            case CompactEntryFocus.Target.Wait:
                return false;
            case CompactEntryFocus.Target.FirstVisibleRow:
                visibleRow!.Focus(_compactEntryFocusState);
                return true;
            case CompactEntryFocus.Target.StateAction:
                action!.Focus(_compactEntryFocusState);
                return true;
            default:
                CompactExpandButton.Focus(_compactEntryFocusState);
                return true;
        }
    }

    private void OnCompactSizeChanged(object sender, SizeChangedEventArgs args) => UpdateCompactTitleLayout();

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        _isWindowActive = args.WindowActivationState != WindowActivationState.Deactivated;
        // UI.11.1 H02 (Cortex S0 D1): a deactivation raises no CaptureLost - a segmented drag in THIS window cancels from here.
        Services.Motion.WindowActivationHub.Default.Publish(AppWindow.Id, _isWindowActive);
        // M15.4a: back in the window, the composition-supplied links read their label and hint again (a change made on a
        // page, or elsewhere, shows without waiting for a navigation). Nothing happens without links.
        if (_isWindowActive) Shell.RefreshLinkText();
    }

    private Microsoft.UI.Xaml.Controls.Button? _returnHeader;
    private string _returnText = string.Empty;
    private string _returnName = string.Empty;

    /// <summary>The shown unlisted page's inner way back (<see cref="ServerMonitor.Features.IServerPageBackTargetOwner"/>),
    /// or null: read when the page is shown, released when it leaves.</summary>
    private ServerMonitor.Features.ServerPageBackTarget? _returnBackTarget;

    /// <summary>
    /// M15.4a: the host-drawn way back above an unlisted page (<see cref="Controls.ShellReturnHeader"/>), created only
    /// when there is an unlisted page; without one the window's tree is unchanged.
    /// </summary>
    private void AddReturnHeader(ILocalizationService localization)
    {
        if (!Shell.HasUnlistedPages) return;
        _returnText = localization.GetString(Controls.ShellReturnHeader.TextResourceKey);
        _returnName = localization.GetString(Controls.ShellReturnHeader.NameResourceKey);
        _returnHeader = Controls.ShellReturnHeader.Create(_returnText, _returnName, OnReturnHeaderInvoked);
        Microsoft.UI.Xaml.Controls.Grid.SetColumn(_returnHeader, 1);
        ShellSurface.Children.Add(_returnHeader);
        Shell.PropertyChanged += OnShellReturnChanged;
        ContentFrame.SizeChanged += OnContentFrameSizeChanged;
        UpdateReturnHeader();
    }

    private void OnShellReturnChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ShellViewModel.IsUnlistedPageShown)) UpdateReturnHeader();
    }

    private void OnContentFrameSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (_returnHeader is not null) _returnHeader.Margin = Controls.ShellReturnHeader.MarginFor(args.NewSize.Width);
        if (ContentFrame.Clip is { } clip) clip.Rect = Controls.ShellReturnHeader.ClipFor(args.NewSize.Width, args.NewSize.Height);
    }

    private void UpdateReturnHeader()
    {
        if (_returnHeader is null) return;
        _returnHeader.Margin = Controls.ShellReturnHeader.MarginFor(ContentFrame.ActualWidth);
        var shown = Shell.IsUnlistedPageShown;
        _returnHeader.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        ContentFrame.Margin = shown ? new Thickness(0, Controls.ShellReturnHeader.FrameOffset, 0, 0) : default;
        // Content scrolled up stops at the header's bottom edge instead of showing through it.
        ContentFrame.Clip = shown
            ? new Microsoft.UI.Xaml.Media.RectangleGeometry { Rect = Controls.ShellReturnHeader.ClipFor(ContentFrame.ActualWidth, ContentFrame.ActualHeight) }
            : null;
        AttachReturnBackTarget(shown ? ContentFrame.Content : null);
        ShowReturnLabel();
    }

    /// <summary>
    /// An unlisted page's view may give the header its inner way back, as a server page's view does (#118): while its
    /// target is set, the header shows "‹ label" and runs the page's own action instead of returning to Settings.
    /// </summary>
    private void AttachReturnBackTarget(object? content)
    {
        ServerMonitor.Features.ServerPageBackTarget? target = null;
        if (content is ServerMonitor.Features.IServerPageBackTargetOwner owner)
        {
            try
            {
                target = owner.BackTarget;
            }
            catch (Exception exception)
            {
                // Never fatal: the header keeps its way back to Settings.
                _logger.LogError("An unlisted page's back target could not be read. Exception type: {ExceptionType}.", exception.GetType().Name);
            }
        }

        if (ReferenceEquals(target, _returnBackTarget)) return;
        DetachReturnBackTarget();
        _returnBackTarget = target;
        if (target is null) return;
        target.Changed += OnReturnBackTargetChanged;
        target.HeadingFocusRequested += OnReturnHeadingFocusRequested;
    }

    private void DetachReturnBackTarget()
    {
        if (_returnBackTarget is null) return;
        _returnBackTarget.Changed -= OnReturnBackTargetChanged;
        _returnBackTarget.HeadingFocusRequested -= OnReturnHeadingFocusRequested;
        _returnBackTarget = null;
    }

    /// <summary>One way back at a time: "‹ Definições", or the page's inner one ("‹ label").</summary>
    private void ShowReturnLabel()
    {
        if (_returnHeader is null) return;
        var label = Controls.ShellReturnHeader.InnerLabel(_returnBackTarget);
        Controls.ShellReturnHeader.SetLabel(_returnHeader, label ?? _returnText, label ?? _returnName);
    }

    private void OnReturnHeaderInvoked()
    {
        if (_returnBackTarget is not { IsSet: true } target)
        {
            Shell.ReturnToSettings();
            return;
        }

        if (!target.TryInvoke(out var failure) && failure is not null)
        {
            // Never fatal: the target clears itself, so "‹ Definições" comes back.
            _logger.LogError("An unlisted page's way back failed. Exception type: {ExceptionType}.", failure.GetType().Name);
        }

        ShowReturnLabel();
    }

    private void OnReturnBackTargetChanged(object? sender, EventArgs args)
    {
        if (DispatcherQueue.HasThreadAccess) ShowReturnLabel();
        else DispatcherQueue.TryEnqueue(ShowReturnLabel);
    }

    /// <summary>The page changed state: the focus goes to its current level 1 heading. A request still queued when the
    /// page has left (the target is gone) does nothing.</summary>
    private void OnReturnHeadingFocusRequested(object? sender, EventArgs args) =>
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_returnBackTarget is null || ContentFrame.Content is not Microsoft.UI.Xaml.Controls.Page page) return;
            ShellPageFocus.FocusHeading(page, force: true, visibleOnly: true);
        });

    /// <summary>
    /// Prism R-3: decides, from MEASURED widths, whether "Expandir" shows its text, and whether the mark / wordmark fit
    /// (CompactTitleLayout). Runs on every size change of the compact root and after the caption reserve is recomputed.
    /// </summary>
    private void UpdateCompactTitleLayout()
    {
        if (CompactRoot.Visibility != Visibility.Visible || CompactRoot.ActualWidth <= 0)
        {
            return;
        }

        var infinite = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
        CompactWordmark.Measure(infinite);
        CompactExpandText.Measure(infinite);
        // SVA-73: measured at the regular padding (never the current one, which is 0 while the button is icon-only).
        var buttonWithText = 2 * CompactTitleLayout.Padding + CompactExpandText.DesiredSize.Width + 6 + 16;
        // UI.10 H07: the strip is below the native captions, so the whole width minus the two 20 edges is available.
        var available = CompactRoot.ActualWidth - CompactDragRegion.Padding.Left - CompactExpandButton.Margin.Right;
        var decision = CompactTitleLayout.Decide(available, CompactBrandMark.Size, CompactWordmark.DesiredSize.Width, buttonWithText);

        CompactExpandText.Visibility = decision.ShowExpandText ? Visibility.Visible : Visibility.Collapsed;
        var side = decision.NarrowButton ? CompactTitleLayout.NarrowPadding : CompactTitleLayout.Padding;
        CompactExpandButton.Padding = decision.ShowExpandText ? new Thickness(side, 0, side, 0) : new Thickness(0);
        CompactExpandButton.Width = decision.ShowExpandText ? double.NaN : CompactTitleLayout.IconButtonWidth;
        CompactBrandMark.Visibility = decision.ShowMark ? Visibility.Visible : Visibility.Collapsed;
        CompactWordmark.Visibility = decision.ShowWordmark ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnXamlRootChanged(Microsoft.UI.Xaml.XamlRoot sender, Microsoft.UI.Xaml.XamlRootChangedEventArgs args) =>
        UpdateCompactCaptionClearance();

    /// <summary>
    /// UI.10 H07: places the compact title strip BELOW the native caption buttons. Its 40 line starts at the caption height
    /// (runtime <c>AppWindow.TitleBar.Height</c>, physical px -> DIPs) + 2, so "Expandir" can end at the content's right edge
    /// without its focus ring reaching the caption band. Never a hardcoded constant: correct across DPI and caption heights.
    /// While the height is not reported yet (0) the provisional XAML value is kept and a later event recomputes it.
    /// </summary>
    /// <summary>UI.12 C-W4: a Compact window's move/resize also refreshes the caption clearance (pure; see OnAppWindowChanged).</summary>
    internal static bool RefreshesCompactClearanceOnAppWindowChange(WindowMode mode, bool didSizeChange, bool didPositionChange) =>
        mode == WindowMode.Compact && (didSizeChange || didPositionChange);

    private void UpdateCompactCaptionClearance()
    {
        var height = _placementAdapter.GetCaptionHeight();
        if (height <= 0 || RootLayout.XamlRoot is not { } xamlRoot)
        {
            return;
        }

        var top = Windowing.TitleBarInsetCalculator.ToTitleStripTopDips(height, xamlRoot.RasterizationScale);
        if (top > 0)
        {
            var drag = CompactDragRegion.Padding;
            CompactDragRegion.Padding = new Thickness(drag.Left, top, drag.Right, drag.Bottom);
            var button = CompactExpandButton.Margin;
            CompactExpandButton.Margin = new Thickness(button.Left, top + Windowing.TitleBarInsetCalculator.ButtonInsetOnStripLine, button.Right, button.Bottom);
            UpdateCompactTitleLayout();
        }
    }

    private void ApplyShellBackground()
    {
        // Styles keep ThemeResource live on this root. UI.8 D-UI8-12: Compact uses the SAME material as the shell (Figma
        // #0E0E0E@.62 / #FFF@.35 = SaWindowMaterialBrush), with the same opaque / High Contrast fallback.
        var key = _usesOpaqueFallback ? "SaOpaqueWindowBackgroundStyle" : "SaShellWindowBackgroundStyle";
        WindowBackground.Style = (Style)Application.Current.Resources[key];
    }

    /// <summary>UI.11.1 H03: one focus capture / restore per theme pass, a newer pass superseding a pending restore.</summary>
    private readonly Services.ThemeRemountFocus _themeRemountFocus = new();

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        ApplyShellBackground();
        UpdateCaptionButtonColors();
        // R-4: remount page CONTENT, never the Frame's Page (Unloaded would dispose per-visit VMs).
        // UI.11.1 H03: ONE focus capture before the first root leaves the tree and ONE restore after all of them (each remount
        // capturing on its own restored "Sistema" last - Beacon S0).
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (Content?.XamlRoot is not { } root)
            {
                return;
            }

            _themeRemountFocus.RemountAll(new Services.RemountFocusPort(new XamlFocusSurface(root, DispatcherQueue)),
            [
                () => ContentFrame.Content is Microsoft.UI.Xaml.Controls.Page page && SaThemeRefresh.Remount(page, restoreFocus: false),
                () => SaThemeRefresh.Remount(Sidebar, Sidebar.Content, content => Sidebar.Content = content, restoreFocus: false),
                () => SaThemeRefresh.Remount(FirstRunView, FirstRunView.Content, content => FirstRunView.Content = content, restoreFocus: false),
                () => SaThemeRefresh.Remount(CompactShellView, CompactShellView.Content, content => CompactShellView.Content = content, restoreFocus: false)
            ]);
            // M15.4a: after the remount, the composition-supplied links read their label and hint again.
            Shell.RefreshLinkText();
        });
    }

    private bool _startingOverview;
    private void OnStandardSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var width = ShellLayout.SidebarWidth(args.NewSize.Width);
        SidebarColumn.Width = new GridLength(width);
        Sidebar.SetRail(width == ShellLayout.RailWidth);
    }
    private void OnShellNavigated(object? sender, EventArgs args)
    {
        if (ContentFrame.Content is not Microsoft.UI.Xaml.Controls.Page page) return;
        var keepSidebar = _startingOverview || Shell.IsSidebarNavigation;
        ShellPageFocus.SetKeepSidebar(page, keepSidebar);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!ReferenceEquals(ContentFrame.Content, page) || Onboarding.IsVisible) return;
            if (keepSidebar) Sidebar.FocusSelected(); // Content pages own H1 / one-shot return focus after Loaded.
        });
    }

    private void OnOnboardingChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(OnboardingViewModel.IsVisible)) return;
        ShellSurface.Visibility = Onboarding.IsVisible ? Visibility.Collapsed : Visibility.Visible;
        FirstRunView.Visibility = Onboarding.IsVisible ? Visibility.Visible : Visibility.Collapsed;
        if (Onboarding.IsVisible) FirstRunView.FocusHeading();
        else if (ContentFrame.Content is Microsoft.UI.Xaml.Controls.Page page)
        {
            ShellPageFocus.SetKeepSidebar(page, false);
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (ReferenceEquals(ContentFrame.Content, page)) ShellPageFocus.FocusHeading(page, force: true);
            });
        }
    }
    private void OnShellKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs args)
    {
        if (args.Key != Windows.System.VirtualKey.F6 || Onboarding.IsVisible || _modeCoordinator.CurrentMode != WindowMode.Standard) return;
        var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(RootLayout.XamlRoot) as DependencyObject;
        var inSidebar = false;
        for (var node = focused; node is not null; node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
            if (ReferenceEquals(node, Sidebar)) { inSidebar = true; break; }
        if (inSidebar && ContentFrame.Content is Microsoft.UI.Xaml.Controls.Page page) ShellPageFocus.FocusHeading(page, force: true);
        else Sidebar.FocusSelected();
        args.Handled = true;
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPresenterChange &&
            sender.Presenter is OverlappedPresenter presenter &&
            presenter.State == OverlappedPresenterState.Minimized)
        {
            // Persist the last good bounds before the window leaves the screen for the tray.
            _modeCoordinator.PersistCurrentBounds();
            _trayService.HandleWindowMinimized();
            return;
        }

        // UI.8 c2 B-2: Compact never stays maximized (caption button, title double-click, Win+Up). Checked before anything
        // is captured, so a maximized Compact is never recorded; the restore raises its own change with the envelope bounds.
        if ((args.DidPresenterChange || args.DidSizeChange || args.DidPositionChange) && _modeCoordinator.HoldCompactRestored())
        {
            return;
        }

        if (_isEnforcingSize || _modeCoordinator.IsApplyingBounds)
        {
            return;
        }

        if (!args.DidSizeChange && !args.DidPositionChange)
        {
            return;
        }

        // UI.12 C-W4 (UI10-H07-DPI-ORDER): moving to a monitor with another DPI changes AppWindow.TitleBar.Height and the
        // XamlRoot scale, in an order that is neither documented nor measured. Recomputing here too (idempotent) makes the
        // final clearance follow the LAST reading whichever event comes last.
        if (RefreshesCompactClearanceOnAppWindowChange(_modeCoordinator.CurrentMode, args.DidSizeChange, args.DidPositionChange))
        {
            UpdateCompactCaptionClearance();
        }

        // Keep the in-memory placement current on every move/resize; the disk write is debounced.
        _modeCoordinator.CaptureCurrentBounds();
        SchedulePersist();

        // UI.8 RC-2: both modes are resizable, so every user resize is held inside the ACTIVE mode's envelope (Standard:
        // its 560×640 floor; Compact: its DIP envelope at the current DPI, frame included). The limits come from the
        // coordinator, never from constants here, so leaving Compact can never leave its maximum on Standard.
        if (args.DidSizeChange)
        {
            EnforceSizeLimits(sender);
        }
    }

    private void EnforceSizeLimits(AppWindow sender)
    {
        // Cortex 8B gate N-4: a minimized window reports its iconized size (and no trustworthy DPI) - never clamp that.
        if (sender.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
        {
            return;
        }

        var size = sender.Size;
        var (width, height) = _modeCoordinator.CurrentSizeLimits().Clamp(size.Width, size.Height);
        if (width == size.Width && height == size.Height)
        {
            return;
        }

        _isEnforcingSize = true;
        sender.Resize(new SizeInt32(width, height));
        _isEnforcingSize = false;
    }

    private void SchedulePersist()
    {
        _persistTimer.Stop();
        _persistTimer.Start();
    }

    private void OnPersistTimerTick(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        _modeCoordinator.PersistCurrentBounds();
    }

    /// <summary>
    /// The close button and Alt-F4 (M13 S2 §D). The window is never destroyed by the platform's own
    /// decision: the coordinator either cancels the close and hides the Dashboard (background monitoring
    /// on), or cancels it and routes into the one authoritative exit. The only close allowed through is
    /// the one <c>Application.Exit()</c> performs itself while already exiting.
    /// </summary>
    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        try
        {
            args.Cancel = _closeCoordinator.HandleCloseRequest();
        }
        catch (Exception exception)
        {
            // A failure here must not trap the user in a window that cannot be closed.
            _logger.LogError(exception, "The window close decision failed; allowing the close.");
            args.Cancel = false;
        }
    }

    /// <summary>
    /// Local window cleanup ONLY (M13 S2 §E). It used to stop the monitoring host from here, which made a
    /// window event define process shutdown semantics; that now belongs exclusively to
    /// <see cref="IAppLifecycleController.RequestExit"/>, and this handler only ever runs as a
    /// CONSEQUENCE of it.
    /// </summary>
    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        Onboarding.PropertyChanged -= OnOnboardingChanged;
        _navigationService.Navigated -= OnShellNavigated;
        StandardRoot.SizeChanged -= OnStandardSizeChanged;
        CompactRoot.SizeChanged -= OnCompactSizeChanged;
        RootLayout.KeyDown -= OnShellKeyDown;
        RootLayout.RemoveHandler(UIElement.KeyDownEvent, _keyInputObserver);
        RootLayout.RemoveHandler(UIElement.PointerPressedEvent, _pointerInputObserver);
        EndCompactEntryFocus();
        _persistTimer.Stop();
        _persistTimer.Tick -= OnPersistTimerTick;
        _modeCoordinator.PersistCurrentBounds();
        _modeCoordinator.ModeChanged -= OnWindowModeChanged;
        if (RootLayout.XamlRoot is { } xamlRoot)
        {
            xamlRoot.Changed -= OnXamlRootChanged;
        }

        AppWindow.Changed -= OnAppWindowChanged;
        AppWindow.Closing -= OnAppWindowClosing;
        RootLayout.ActualThemeChanged -= OnActualThemeChanged;
        Services.Motion.MotionPolicy.Source.Changed -= OnReducedMotionChanged;
        Activated -= OnWindowActivated;
        if (_returnHeader is not null)
        {
            Shell.PropertyChanged -= OnShellReturnChanged;
            ContentFrame.SizeChanged -= OnContentFrameSizeChanged;
            DetachReturnBackTarget();
        }
        Closed -= OnWindowClosed;
    }
}
