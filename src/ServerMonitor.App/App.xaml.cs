using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using ServerMonitor.App.Features;
using ServerMonitor.App.Services;
using ServerMonitor.App.ViewModels;
using ServerMonitor.App.Views;
using ServerMonitor.Collectors;
using ServerMonitor.Collectors.Linux;
using ServerMonitor.Collectors.MacOS;
using ServerMonitor.Collectors.Workloads;
using ServerMonitor.Core.Backup;
using ServerMonitor.Core.Domain;
using ServerMonitor.Core.History;
using ServerMonitor.Core.Interfaces;
using ServerMonitor.Core.Monitoring;
using ServerMonitor.Core.Probes;
using ServerMonitor.Core.Workloads;
using ServerMonitor.Features;
using ServerMonitor.Infrastructure.Backup;
using ServerMonitor.Infrastructure.Collectors.Linux;
using ServerMonitor.Infrastructure.Collectors.MacOS;
using ServerMonitor.Infrastructure.Collectors.Workloads;
using ServerMonitor.Infrastructure.Discovery;
using ServerMonitor.Infrastructure.Persistence;
using ServerMonitor.Infrastructure.Security;
using ServerMonitor.Infrastructure.SSH;
using ServerMonitor.Infrastructure.SshConfig;
using ServerMonitor.App.Windowing;
using ServerMonitor.WidgetContract;
using ServerMonitor.ActivationContract;

namespace ServerMonitor.App;

public partial class App : Application
{
    private Window? _mainWindow;

    // Converges widget/protocol activation onto the single UI instance (ADR-018 §4). The executor runs
    // the navigation on the UI thread; the router buffers an intent that arrives before the shell is ready.
    private readonly ActivationRouter _activationRouter;

#if DEBUG
    // UI.2 S2: --qa-components / --qa-tokens run the Debug-only component gallery INSTEAD of the application.
    private readonly bool _galleryMode;
#endif

    public App()
    {
        // Built first so the gallery branch below can return early. Constructing the router is inert: it only
        // executes intents after MarkReady, which the gallery never calls (and it is never attached to Program).
        _activationRouter = new ActivationRouter(ExecuteActivationIntent);

#if DEBUG
        // UI.2 S2: the gallery short-circuits BEFORE the host is built - no services, tray, notifications,
        // engine, settings or Credential Manager - and loads only App.xaml (tokens + components).
        // ServicesHost stays null, so anything that reaches for it fails loudly (GalleryShortCircuitPrecedesHostConstruction).
        if (Qa.Gallery.QaGalleryComposition.IsRequested())
        {
            Qa.Gallery.QaGalleryComposition.InitializeBeforeResources();
            _galleryMode = true;
            InitializeComponent();
            return;
        }
#endif
#if DEBUG
        // UI.3 gate 1A (fail-closed): a --qa-* modifier without an isolated harness would run the production composition
        // against real data; the process ends here (exit 3), before anything is composed.
        Qa.QaStartupIsolation.RefuseUnisolatedLaunch();
#endif

        ServicesHost = BuildServicesHost(ConfigureApplicationServices);
        // UI.12 C-L8: fire-and-forget UI failures are reported here (operation + exception type only, no message).
        var uiFailureLogger = ServicesHost.Services.GetRequiredService<ILogger<App>>();
        UiFireAndForget.Report = (operation, exceptionType) =>
            uiFailureLogger.LogError("Unhandled failure in {Operation} ({ExceptionType}); the app keeps running.", operation, exceptionType);
        // Attach the router to the single activation hand-off now that it exists: this atomically flushes
        // the latest intent buffered before this App object was built (the cold launch, or a redirect that
        // raced construction). The router buffers it internally until the shell signals ready (§M-1).
        var activation = ServicesHost.Services.GetRequiredService<ActivationLatch>();
        Program.AttachActivationConsumer(intent =>
        {
            activation.Record();
            _activationRouter.Route(intent);
        });

        // M13 S2 requirement 1. The process no longer ends because the last window closed, which is what
        // lets the Dashboard be hidden while monitoring continues (QA-8). It lands ONLY together with the
        // full exit path: on its own it produces the measured zombie — a live process with a stopped
        // engine, no tray and a frozen snapshot. Every true exit now reaches Application.Exit() exactly
        // once, and a termination watchdog backs it up.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;

        // UI.11 (Prism F09, Cortex §4): ONE Reduced Motion source for the process, on the UI thread, before any window or
        // template asks it. Debug-only: --qa-reduced-motion pins it on without touching the system setting.
#if DEBUG
        Services.Motion.MotionPolicy.Install(Services.Motion.MotionPolicy.CreateSystemSource(
            forceReduced: QaReducedMotionPolicy.IsRequested(Environment.GetCommandLineArgs(), isDebugBuild: true)));
#else
        Services.Motion.MotionPolicy.Install(Services.Motion.MotionPolicy.CreateSystemSource(forceReduced: false));
#endif
#if DEBUG
        // UI.3 gate 1A (fail-closed): a harness launch whose composition still reaches real user data aborts here,
        // before the host starts and before OnLaunched touches the trust store.
        Qa.QaStartupIsolation.VerifyOrThrow(ServicesHost.Services);
        var resourcesStarted = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
        InitializeComponent();
#if DEBUG
        Qa.QaStartupMarker.ResourcesLoaded(resourcesStarted);
#endif
    }

    /// <summary>
    /// Runs one activation intent on the UI thread: navigate to the dashboard, and for an OpenServer
    /// deep-link ask the dashboard to focus that server (best-effort; a removed server just shows the
    /// dashboard, §11). All navigation converges here — the widget never opens a second UI (§6).
    /// </summary>
    private void ExecuteActivationIntent(ActivationIntent intent)
    {
        // A headless process has no window yet, so "no window" can no longer mean "drop the intent":
        // RestoreAndActivate materializes one below. What is still needed is a dispatcher to run on.
        var dispatcher = _mainWindow?.DispatcherQueue ?? _uiDispatcherQueue;
        if (dispatcher is null)
        {
            return; // shell not ready; the router only executes after MarkReady, so this is defensive
        }

        dispatcher.TryEnqueue(() =>
        {
            try
            {
                ServicesHost.Services.GetRequiredService<OnboardingViewModel>().SuppressForActivation();
                // QA-2 / UI.8 D-UI8-10: a widget activation must SURFACE the Dashboard even in Compact mode, so the window
                // is brought back in Standard. The switch happens INSIDE RestoreAndActivateStandard, after the window is
                // materialized: switching here first was a no-op in a headless process (the mode coordinator is
                // initialized by the window), which then opened in its persisted Compact mode with the server behind it.
                // The exit guard below therefore runs in Standard, where its dialog fits. Single-instance unchanged.
                ServicesHost.Services.GetRequiredService<IApplicationWindowController>().RestoreAndActivateStandard();
                var navigation = ServicesHost.Services.GetRequiredService<INavigationService>();

                // UI.7 H-UI7-3: an activation leaves the current page through the SAME exit guard as every other
                // navigation. An editor with unsaved changes asks "Descartar alterações?" first; keeping them drops the
                // activation (nothing is ever saved implicitly, and the editor never keeps running behind another page).
                navigation.LeaveCurrentPageForActivation(() =>
                {
                    navigation.GoToDashboard();

                    var dashboard = ServicesHost.Services.GetRequiredService<DashboardViewModel>();
                    if (intent.Kind == ActivationIntentKind.OpenServer && intent.ServerId is { } serverId)
                    {
                        dashboard.FocusServer(serverId);
                    }
                    else
                    {
                        // A dashboard intent supersedes an older, still-pending server-focus request (§M-3).
                        dashboard.ClearServerFocus();
                    }
                });
            }
            catch (Exception exception)
            {
                ServicesHost.Services.GetRequiredService<ILogger<App>>()
                    .LogError(exception, "Server Monitor could not process a widget activation.");
            }
        });
    }

    public static IHost ServicesHost { get; private set; } = null!;

    /// <summary>
    /// True once the process has committed to a true exit. Read by the activation gate in
    /// <c>Program</c>: EXIT WINS, so an activation that arrives during the drain is discarded rather than
    /// materializing UI or cancelling the shutdown.
    /// </summary>
    public bool IsExiting =>
        ServicesHost is not null
        && ServicesHost.Services.GetService<IAppLifecycleController>() is { IsExiting: true };

    /// <summary>
    /// The one call that ends the dispatcher. With <c>DispatcherShutdownMode.OnExplicitShutdown</c>
    /// nothing else terminates the process, which is exactly why hiding the window is now safe — and why
    /// every true-exit path must reach here. Marshalled to the UI thread, because a tray or watchdog
    /// caller may not be on it.
    /// </summary>
    private static void ExitApplication()
    {
        if (Current is not App app)
        {
            return;
        }

        var dispatcher = app._mainWindow?.DispatcherQueue ?? _uiDispatcherQueue;
        if (dispatcher is null || dispatcher.HasThreadAccess)
        {
            app.Exit();
            return;
        }

        if (!dispatcher.TryEnqueue(app.Exit))
        {
            app.Exit();
        }
    }

    private static DispatcherQueue? _uiDispatcherQueue;

    /// <summary>
    /// Invoked when a second launch (or a redirected notification activation) is forwarded to this, the
    /// single primary instance (M12/ADR-017 §6). Restores and foregrounds the one authoritative window in
    /// its current presentation (Standard / Compact / tray) — never creating another. Any deep-link intent
    /// is routed separately through the activation hand-off (see <c>Program.OnActivated</c>), so this only
    /// restores the window. Marshals to the UI thread because <c>AppInstance.Activated</c> fires off it.
    /// </summary>
    public void RestoreOnRedirect()
    {
        // Headless has no window; the controller materializes one. Only a missing dispatcher (the shell
        // has not started at all) means there is nothing to do yet.
        var dispatcher = _mainWindow?.DispatcherQueue ?? _uiDispatcherQueue;
        if (dispatcher is null)
        {
            return;
        }

        var enqueued = dispatcher.TryEnqueue(() =>
        {
            try
            {
                ServicesHost.Services
                    .GetRequiredService<IApplicationWindowController>()
                    .RestoreAndActivate();
            }
            catch (Exception exception)
            {
                ServicesHost.Services
                    .GetRequiredService<ILogger<App>>()
                    .LogError(exception, "Server Monitor could not restore the window on reactivation.");
            }
        });

        if (!enqueued)
        {
            // The UI dispatcher is shutting down (the window is closing as this activation arrived).
            // Nothing to restore; the reactivation is intentionally dropped.
            ServicesHost.Services
                .GetRequiredService<ILogger<App>>()
                .LogWarning("Reactivation ignored: the UI dispatcher queue is shutting down.");
        }
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
#if DEBUG
        // UI.2 S2: before StartupRestoreRecovery and OrphanTemporaryCleaner - the gallery touches no user data.
        if (_galleryMode)
        {
            Qa.Gallery.QaGalleryComposition.Launch();
            return;
        }
#endif

        try
        {
            _uiDispatcherQueue = DispatcherQueue.GetForCurrentThread();

            // M14.6 §5.2: finish or undo an interrupted restore BEFORE any configuration store or the engine is
            // created. Only a launch that owns the single-instance key recovers (Cortex-2): nothing else can write.
            await StartupRestoreRecovery.RunAsync(
                ServicesHost.Services,
                Environment.GetCommandLineArgs(),
#if DEBUG
                isDebugBuild: true);
#else
                isDebugBuild: false);
#endif

            // A watchdog termination can only ever orphan one known temporary; clean exactly that one
            // (Vigil C10) before anything reads or writes the trust store.
            ServicesHost.Services.GetRequiredService<OrphanTemporaryCleaner>().CleanKnownHostTemporary(
                ServicesHost.Services.GetRequiredService<HostKeyTrustStorageOptions>().FilePath);
            ServicesHost.Services.GetRequiredService<OrphanTemporaryCleaner>().CleanKnownHostTemporary(
                ServicesHost.Services.GetRequiredService<RoutedHostKeyTrustStorageOptions>().FilePath);

            // Headless (--background) starts monitoring and the tray but creates NO window: a
            // never-activated background process IS the BACKGROUND state. A later legitimate activation
            // materializes the Dashboard through this factory (M13 S2 §B.2).
            var windowController = ServicesHost.Services.GetRequiredService<ApplicationWindowController>();
            windowController.AttachWindowFactory(() => ServicesHost.Services.GetRequiredService<MainWindow>());

            var startsHeadless = Program.LaunchMode == LaunchMode.Background;
            if (!startsHeadless)
            {
                // The tray hosted service is UI-thread-bound and the alert activation path must
                // restore this exact window. Attach it before starting the host, but activate it
                // only after every lifecycle participant has started successfully.
                _mainWindow = ServicesHost.Services.GetRequiredService<MainWindow>();
            }

            await ServicesHost.StartAsync();

            // UI.9 D-UI9-6: the widget snapshot must follow fleet changes (delete/hide/add) and reflect the
            // startup fleet, not only cycle completions. Optional by design: the Debug QA compositions do not
            // register the recorder, and Start() never throws.
            ServicesHost.Services.GetService<WidgetSnapshotRecorder>()?.Start();

            // BLOCKING FIX (Prism, M13 S2-T). Resolving this is what SUBSCRIBES it to the affordance
            // source, and Evaluate() is what makes the process act on the state it already has. Until
            // now it was constructed lazily by WindowCloseCoordinator's lambda, so nothing evaluated it
            // until the user's FIRST close — and the two situations that matter both happen before that:
            //
            //   * a --background launch whose registration failed published Unavailable to NOBODY, and
            //     the process went on monitoring, invisible, with no way out. That is A12, the exact
            //     thing this slice exists to remove.
            //   * in the foreground, a Lost before the first close degraded nothing: the icon vanished
            //     silently and the next close quit with no explanation.
            //
            // Placed AFTER StartAsync so the tray has already attempted its registration and the state is
            // real rather than the fail-closed initial value, and BEFORE the activation branch so a
            // degraded foreground launch navigates to Settings -> Background while the window is still
            // hidden, instead of showing the Dashboard for a frame first.
            EvaluateStartupAffordance(ServicesHost.Services);

            if (!startsHeadless)
            {
#if DEBUG
                Qa.QaStartupMarker.Arm(_mainWindow!);
#endif
                _mainWindow!.Activate();
#if DEBUG
                Qa.QaStartupMarker.ShellActivated();
#endif
            }
            else
            {
                ServicesHost.Services
                    .GetRequiredService<ILogger<App>>()
                    .LogInformation("Server Monitor started in background mode; no window was created.");
            }

            // The shell is ready: drain the single latest activation intent. Everything — this cold launch's
            // own activation and every redirect that arrived during startup — has already been funneled
            // through the one hand-off into the router, so exactly the most recent intent runs, once, with a
            // single consistent ordering (§M-1). No cold re-read, no second claim.
            _activationRouter.MarkReady();

            ServicesHost.Services
                .GetRequiredService<ILogger<App>>()
                .LogInformation("Server Monitor shell started.");
        }
        catch (Exception exception)
        {
            HandleStartupFailure(ServicesHost.Services, exception, Program.StartupExitCode, Exit);
        }
    }

    /// <summary>
    /// The body of <c>OnLaunched</c>'s catch, invocable for the same reason <see cref="EvaluateStartupAffordance"/> is:
    /// <c>OnLaunched</c> needs a XAML runtime. UI.12 C-S1a: the failure is recorded in the process exit code FIRST, before
    /// anything that can throw (resolving the logger, the exit itself), so <c>Main</c> never returns 0 after it.
    /// </summary>
    internal static void HandleStartupFailure(
        IServiceProvider services,
        Exception exception,
        StartupExitCode exitCode,
        Action exitApplication)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(exitCode);
        ArgumentNullException.ThrowIfNull(exitApplication);

        exitCode.RecordStartupFailure();
        services
            .GetRequiredService<ILogger<App>>()
            .LogCritical(exception, "Server Monitor could not start.");
        try
        {
            // The same authoritative exit as every other path: one drain, one Exit, one watchdog.
            services
                .GetRequiredService<IAppLifecycleController>()
                .RequestExit(ExitReason.StartupFailure);
        }
        catch (Exception shutdownException)
        {
            services
                .GetRequiredService<ILogger<App>>()
                .LogError(shutdownException, "Server Monitor startup cleanup failed.");
            exitApplication();
        }
    }
    /// <summary>
    /// Subscribes the degraded-session policy and makes the process act on the affordance state it
    /// already has.
    /// <para>
    /// An invocable method rather than two statements inside <c>OnLaunched</c>, for the same reason
    /// <see cref="ConfigureApplicationServices"/> is one: <c>OnLaunched</c> needs a XAML runtime, so
    /// anything only reachable from there is only reachable by a human with a desktop. Here the whole
    /// behaviour — resolve, subscribe, evaluate, degrade — runs in a test against the real composition.
    /// </para>
    /// </summary>
    internal static void EvaluateStartupAffordance(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Resolving it is half the fix: the constructor is what subscribes to the affordance source, so
        // a lifecycle nobody resolves is a policy that never hears anything. Evaluate() is the other
        // half: it acts on the state that already exists rather than waiting for a change.
        // CONNECTED, not handed out. Nothing in the program returns the capability, so this is the only
        // place it comes into existence and it is pushed straight into its two receivers. It must happen
        // before the affordance is evaluated, because evaluating it can already decide to hide.
        services.GetRequiredService<ApplicationWindowController>().ConnectHideCapability(
            services.GetRequiredService<TrayAffordanceLifecycle>(),
            (ExitSequence)services.GetRequiredService<IExitSequence>());

        services.GetRequiredService<TrayAffordanceLifecycle>().Evaluate();
    }

    /// <summary>
    /// Builds the application host and applies the UI language BEFORE anything can load a resource: the host is
    /// returned only after <see cref="ILocalizationService.InitializeFromSystem"/> ran, so the normal launch cannot
    /// obtain its services without the startup language resolution (REL.0C). An invocable method for the same reason
    /// as <see cref="ConfigureApplicationServices"/>: the App constructor needs a XAML runtime, this does not, so a
    /// test runs it with its own composition.
    /// <para>
    /// REL.0E: the final UI language then becomes the process UI culture (<see cref="AppFormattingCulture"/>), so numbers
    /// and dates format in the language of the text. <paramref name="applyUiCulture"/> is a test seam (null = the process
    /// setter): the culture is process-wide, so a test that does not assert it records it instead of changing it under
    /// the parallel suite.
    /// </para>
    /// </summary>
    internal static IHost BuildServicesHost(Action<IServiceCollection> configureServices, Action<CultureInfo>? applyUiCulture = null)
    {
        ArgumentNullException.ThrowIfNull(configureServices);
        applyUiCulture ??= AppFormattingCulture.SetProcessUiCulture;

        var host = Microsoft.Extensions.Hosting.Host
            .CreateDefaultBuilder()
            .ConfigureLogging(logging =>
            {
                logging.ClearProviders();
                logging.AddDebug();
                logging.SetMinimumLevel(LogLevel.Information);
            })
            .ConfigureServices(configureServices)
            .Build();

#if DEBUG
        // Debug-only QA: --qa-ui-language <tag> forces the UI language before the first ResourceLoader
        // (LocalizationService loads lazily) and before InitializeComponent resolves any x:Uid.
        Qa.QaUiLanguageComposition.ApplyRequested();
        // REL.0D: the startup language step now writes a file (language-settings.json), so a harness launch is checked
        // for real data roots BEFORE it, not only in the constructor afterwards. Inert outside a --qa* launch.
        Qa.QaStartupIsolation.VerifyOrThrow(host.Services);
#endif
        var localization = host.Services.GetRequiredService<ILocalizationService>();
        localization.InitializeFromSystem();
        // REL.0E: only now, with the language final for this process. The real platform read the Windows culture when
        // the service was resolved just above, so the recovery hint and "Use system language" keep seeing Windows.
        // Fix round 1 (Cortex M-1): the service's formatting decision, not the raw override.
        AppFormattingCulture.Apply(localization.FormattingCultureName, applyUiCulture);
        return host;
    }

    /// <summary>
    /// The composition root, as an invocable method rather than a lambda.
    /// <para>
    /// It was a lambda, and that made one architectural rule unprovable: CV-20 requires that nothing
    /// registers <c>INativeTrayRegistration</c> in the container, and a test can only check that by
    /// looking at the <see cref="ServiceDescriptor"/>s the root REALLY produces. Reading the source text
    /// instead would pass over a registration written any other way. Extracting the seam is what turns
    /// that condition from a claim into a check.
    /// </para>
    /// <para>
    /// Everything it touches is static, so a test may call it with a bare
    /// <see cref="ServiceCollection"/> and inspect the result without building a host, showing a window
    /// or starting anything.
    /// </para>
    /// </summary>
    internal static void ConfigureApplicationServices(IServiceCollection services)
    {
        // REL.0D: the language override's provenance (language-settings.json) - "Use system language" persists, and only an
        // override the app itself wrote is ever re-resolved.
        services.AddSingleton(LanguageSettingsStorageOptions.ForCurrentUser());
        services.AddSingleton<ILanguageSettingsStore, JsonLanguageSettingsStore>();
        services.AddSingleton<ILocalizationService, LocalizationService>();
        services.AddSingleton<LanguageRecoveryHintViewModel>();
        // THEME-1: the saved theme choice (theme-settings.json), restored by ThemeService before any root attaches.
        services.AddSingleton(ThemeSettingsStorageOptions.ForCurrentUser());
        services.AddSingleton<IThemePreferenceStore, JsonThemePreferenceStore>();
        services.AddSingleton<IThemeService, ThemeService>();
        // SVA-66: the welcome screen's remembered "Not now" / "Explore first" (onboarding-settings.json), read by
        // OnboardingViewModel before it first decides whether to show.
        services.AddSingleton(OnboardingSettingsStorageOptions.ForCurrentUser());
        services.AddSingleton<IOnboardingDismissalStore, JsonOnboardingDismissalStore>();
        // SVA-16: the last problem notified per server (alert-state.json), so the same ongoing problem never alerts
        // again after a restart. Read by ServerAlertCoordinator when it starts.
        services.AddSingleton(AlertStateStorageOptions.ForCurrentUser());
        services.AddSingleton<IAlertStateStore, JsonAlertStateStore>();
        services.AddSingleton<IAppVersionProvider, AppVersionProvider>();
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IWindowContext, WindowContext>();
        services.AddSingleton<IPrivateKeyFilePicker, PrivateKeyFilePicker>();
        services.AddSingleton<IServerConnectionStateStore, ServerConnectionStateStore>();
        services.AddSingleton<IServerDialogService, ServerDialogService>();
        // UI.7 B-3: the editor page's single lifetime owner, its return-focus slot and its discard confirmation.
        services.AddSingleton<ServerEditorReturnFocus>();
        services.AddSingleton<IServerEditorDiscardPrompt, ServerEditorDiscardPrompt>();
        services.AddSingleton<IServerEditorSession>(sp => new ServerEditorSession(
            sp.GetRequiredService<IServerValidator>(),
            sp.GetRequiredService<ISshConnectionService>(),
            sp.GetRequiredService<IHostKeyTrustStore>(),
            sp.GetRequiredService<IRoutedHostKeyTrustStore>(),
            sp.GetRequiredService<IServerConnectionStateStore>(),
            sp.GetRequiredService<IPrivateKeyFilePicker>(),
            sp.GetRequiredService<ILocalizationService>(),
            sp.GetRequiredService<ISshConfigImportSource>(),
            sp.GetRequiredService<ILocalSshKeyDiscovery>(),
            sp.GetRequiredService<INavigationService>(),
            sp.GetRequiredService<ServerEditorReturnFocus>(),
            sp.GetRequiredService<ILogger<ServerEditorSession>>(),
            FocusOrigin.CaptureName(sp.GetRequiredService<IWindowContext>()),
            sp.GetRequiredService<IServerService>(),
            sp.GetRequiredService<ServerEditorSavedNotice>()));
        services.AddSingleton<ServerEditorSavedNotice>();
        services.AddSingleton(sp => new AppShutdownCoordinator(
            () => ServicesHost,
            sp.GetRequiredService<ILogger<AppShutdownCoordinator>>()));

        // M13 S2 lifecycle. ONE authoritative exit, one owner of FOREGROUND/BACKGROUND/EXITING,
        // and a watchdog that guarantees the process really ends. The exit sequence is resolved
        // lazily by the controller because the tray and the notification service depend on the
        // controller in turn.
        // Registered as EXISTING INSTANCES owned by the process, never as container-created
        // singletons: the container must not be able to own, dispose or otherwise end the
        // watchdog, because the host it lives in is the very thing the watchdog guards against
        // (M13 S2 §F.3). Neither type implements IDisposable, so the container cannot dispose
        // them even by mistake.
        services.AddSingleton(Program.TerminationWatchdog);
        services.AddSingleton(Program.ProcessTerminator);
        services.AddSingleton<IExitSequence>(sp => new ExitSequence(
            sp.GetRequiredService<IUserNotificationService>(),
            sp.GetRequiredService<IServerAlertCoordinator>(),
            sp.GetRequiredService<IRefreshAllCoordinator>(),
            sp.GetRequiredService<TrayService>(),
            sp.GetRequiredService<ApplicationWindowController>(),
            sp.GetRequiredService<AppShutdownCoordinator>(),
            sp.GetRequiredService<ILogger<ExitSequence>>()));
        // CV-17. The notice hangs off the exit path's EXISTING CAS: the controller calls this only on the
        // branch that won the transition to Exiting, so an exit the user asked for never produces it.
        services.AddSingleton(sp => new FailSafeExitNotice(
            sp.GetRequiredService<IUserNotificationService>,
            sp.GetRequiredService<ILocalizationService>(),
            sp.GetRequiredService<ILogger<FailSafeExitNotice>>()));
        services.AddSingleton<IAppLifecycleController>(sp => new AppLifecycleController(
            sp.GetRequiredService<IExitSequence>,
            ExitApplication,
            sp.GetRequiredService<ITerminationWatchdog>(),
            sp.GetRequiredService<IProcessTerminator>(),
            sp.GetRequiredService<ILogger<AppLifecycleController>>(),
            Program.LaunchMode,
            terminationDeadline: null,
            onExitCommitted: sp.GetRequiredService<FailSafeExitNotice>().OnExitCommitted));
        services.AddSingleton(BackgroundSettingsStorageOptions.ForCurrentUser());
        services.AddSingleton<JsonBackgroundMonitoringSettingsService>();
        services.AddSingleton<IBackgroundMonitoringSettingsService>(sp =>
            sp.GetRequiredService<JsonBackgroundMonitoringSettingsService>());
        services.AddSingleton<IBackgroundNoticePresenter>(sp => new BackgroundNoticePresenter(
            sp.GetRequiredService<IBackgroundMonitoringSettingsService>(),
            sp.GetRequiredService<IUserNotificationService>(),
            sp.GetRequiredService<ILocalizationService>(),
            sp.GetRequiredService<IAppLifecycleController>(),
            sp.GetRequiredService<ILogger<BackgroundNoticePresenter>>(),
            sp.GetRequiredService<INotificationRegistrationEvidence>()));
        services.AddSingleton<IBackgroundDegradationNotice, BackgroundDegradationNotice>();

        // M13 S2-T. ONE owner of the icon, and the affordance state comes from the BOOL the shell
        // actually returned. OwnedTrayIconAdapter is registered once and exposed under both roles:
        // registering it twice would create two owners of one Shell_NotifyIcon registration, which is
        // the ambiguity this slice exists to remove. The old WinUIEx adapter is gone — not kept as a
        // fallback, because a fallback is a second owner by another name.
        services.AddSingleton(sp => new Shell.Tray.OwnedTrayIconAdapter(
            sp.GetRequiredService<IThemeService>(),
            sp.GetRequiredService<ILocalizationService>(),
            sp.GetRequiredService<IAppLifecycleController>,
            sp.GetRequiredService<IProcessTerminator>(),
            sp.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton<ITrayAffordanceSource>(sp =>
            sp.GetRequiredService<Shell.Tray.OwnedTrayIconAdapter>());
        services.AddSingleton<ITrayIconAdapter>(sp =>
            sp.GetRequiredService<Shell.Tray.OwnedTrayIconAdapter>());
        services.AddSingleton(sp => new TrayAffordanceLifecycle(
            sp.GetRequiredService<ITrayAffordanceSource>(),
            sp.GetRequiredService<IApplicationWindowController>(),
            sp.GetRequiredService<IBackgroundDegradationNotice>(),
            sp.GetRequiredService<IAppLifecycleController>(),
            sp.GetRequiredService<IBackgroundNoticePresenter>(),
            sp.GetRequiredService<ILogger<TrayAffordanceLifecycle>>()));
        services.AddSingleton<OrphanTemporaryCleaner>();
        services.AddSingleton(sp => new WindowCloseCoordinator(
            sp.GetRequiredService<IAppLifecycleController>(),
            sp.GetRequiredService<IBackgroundMonitoringSettingsService>(),
            operation => sp.GetRequiredService<TrayAffordanceLifecycle>().Perform(operation),
            sp.GetRequiredService<ILogger<WindowCloseCoordinator>>()));

        // M8 application-shell services. All Windows-specific behavior stays behind
        // fakeable boundaries; alert policy observes M6 but never performs SSH itself.
        services.AddSingleton(NotificationSettingsStorageOptions.ForCurrentUser());
        services.AddSingleton<JsonNotificationSettingsService>();
        services.AddSingleton<INotificationSettingsService>(sp =>
            sp.GetRequiredService<JsonNotificationSettingsService>());
        services.AddSingleton<ApplicationWindowController>();
        services.AddSingleton<IApplicationWindowController>(sp =>
            sp.GetRequiredService<ApplicationWindowController>());

        // THE HIDE CAPABILITY IS NEVER REGISTERED. Putting it in the container would hand it to every
        // consumer that asks, which is exactly the state this replaces — see IWindowHideCapability. It is
        // constructed here and passed BY TYPE to the two holders the design intends: the guarded
        // operation (TrayAffordanceLifecycle) and the authorised exit path (ExitSequence). An
        // architecture test enumerates them and fails if a third appears.

        // M9 compact widget mode. One window, two presentations. The placement store is the
        // real JSON file by default; the --qa-compact harness overrides it further below to
        // force Compact mode without touching the file. The adapter is the single native
        // window boundary; the coordinator sequences every Standard ⇄ Compact transition.
        services.AddSingleton(WindowPlacementStorageOptions.ForCurrentUser());
        services.AddSingleton<JsonWindowPlacementStore>();
        services.AddSingleton<IWindowPlacementStore>(sp =>
            sp.GetRequiredService<JsonWindowPlacementStore>());
        services.AddSingleton<AppWindowPlacementAdapter>();
        services.AddSingleton<IWindowPlacementAdapter>(sp =>
            sp.GetRequiredService<AppWindowPlacementAdapter>());
        services.AddSingleton<WindowModeCoordinator>();
        services.AddSingleton<IWindowModeCoordinator>(sp =>
            sp.GetRequiredService<WindowModeCoordinator>());
        services.AddSingleton<WindowModeViewModel>();
        services.AddSingleton<RefreshAllCoordinator>();
        services.AddSingleton<IRefreshAllCoordinator>(sp =>
            sp.GetRequiredService<RefreshAllCoordinator>());
        services.AddSingleton(sp => new TrayService(
            sp.GetRequiredService<ITrayIconAdapter>(),
            sp.GetRequiredService<IApplicationWindowController>(),
            // The minimize hide goes through the SAME guard as the close hide; TrayService asks and does
            // not hold the capability.
            operation => sp.GetRequiredService<TrayAffordanceLifecycle>().Perform(operation),
            sp.GetRequiredService<IRefreshAllCoordinator>(),
            sp.GetRequiredService<IServerAlertCoordinator>(),
            sp.GetRequiredService<IAppLifecycleController>(),
            sp.GetRequiredService<ILogger<TrayService>>()));
        // M13-QA-12. The evidence SEAM stays — it is what keeps a silent registration failure from being
        // shippable again — but the QA-only file sink does not: production collects nothing. A recoverable
        // log sink is a product decision (location, retention, contents) that has not been taken.
        services.AddSingleton<INotificationRegistrationEvidence>(NullNotificationRegistrationEvidence.Instance);
        services.AddSingleton<WindowsAppNotificationService>();
        services.AddSingleton<IUserNotificationService>(sp =>
            sp.GetRequiredService<WindowsAppNotificationService>());
        services.AddSingleton<ServerAlertCoordinator>();
        services.AddSingleton<IServerAlertCoordinator>(sp =>
            sp.GetRequiredService<ServerAlertCoordinator>());

        services.AddSingleton(ServerStorageOptions.ForCurrentUser());
        services.AddSingleton(HostKeyTrustStorageOptions.ForCurrentUser());
        // Routed trust lives in a sibling file derived from the direct store's path, never the same file.
        services.AddSingleton(sp => RoutedHostKeyTrustStorageOptions.From(
            sp.GetRequiredService<HostKeyTrustStorageOptions>()));
        // M14.6 §5.5: one data-layer gate for every ordinary configuration writer.
        services.AddSingleton(_ => new ConfigurationWriteGate());
        services.AddSingleton<IConfigurationWriteGate>(sp => sp.GetRequiredService<ConfigurationWriteGate>());
        services.AddSingleton<IServerValidator, ServerValidator>();
        services.AddSingleton<JsonServerRepository>();
        services.AddSingleton<IServerRepository>(sp => sp.GetRequiredService<JsonServerRepository>());
        services.AddSingleton<IServerService, ServerService>();

        // The raw store is reachable only as UngatedCredentialStore (backup engine + startup recovery);
        // every ordinary caller gets the gated decorator.
        services.AddSingleton<WindowsCredentialStore>();
        services.AddSingleton(sp => new UngatedCredentialStore(sp.GetRequiredService<WindowsCredentialStore>()));
        services.AddSingleton<IServerCredentialStore>(sp => new GatedCredentialStore(
            sp.GetRequiredService<UngatedCredentialStore>().Store,
            sp.GetRequiredService<IConfigurationWriteGate>()));
        services.AddSingleton<IServerProfileService>(sp => new ServerProfileService(
            sp.GetRequiredService<IServerService>(),
            sp.GetRequiredService<IServerCredentialStore>(),
            sp.GetRequiredService<IConfigurationWriteGate>(),
            failure => sp.GetRequiredService<ILogger<ServerProfileService>>().LogWarning(
                "The {Operation} was saved, but retiring the old credential failed ({ExceptionType}, 0x{HResult:X8}); it is left orphaned.",
                failure.Operation,
                failure.ExceptionType,
                failure.HResult)));
        services.AddSingleton<JsonHostKeyTrustStore>();
        services.AddSingleton<IHostKeyTrustStore>(sp => sp.GetRequiredService<JsonHostKeyTrustStore>());
        services.AddSingleton<JsonRoutedHostKeyTrustStore>();
        services.AddSingleton<IRoutedHostKeyTrustStore>(sp => sp.GetRequiredService<JsonRoutedHostKeyTrustStore>());

        // M14.6 encrypted backup & restore (Community: no entitlement check anywhere on this path).
        services.AddSingleton<IPortableSettingsParticipant, PortableSettingsParticipant>();
        services.AddSingleton<IRestoreMonitoringControl, RestoreMonitoringControl>();
        services.AddSingleton<RestoreRecoveryStatus>();
        services.AddSingleton(sp => new BackupServiceOptions
        {
            AppVersion = sp.GetRequiredService<IAppVersionProvider>().DisplayVersion
        });
        services.AddSingleton<ConfigurationBackupService>();
        services.AddSingleton<IConfigurationBackupService>(sp => sp.GetRequiredService<ConfigurationBackupService>());
        services.AddSingleton<ISshConfigImportSource, SshConfigFileImportSource>();
        // M14.5: default keys in ~/.ssh, metadata only (never opened). Parameterless ctor = the real profile.
        services.AddSingleton<ILocalSshKeyDiscovery>(_ => new LocalSshKeyDiscovery());
#if DEBUG
        // Debug-only QA: --qa-ssh-config <dir> roots the import AND key discovery at a fixture profile instead of ~/.ssh.
        if (Qa.QaSshConfigComposition.RequestedProfile() is { } qaSshConfigProfile)
        {
            Qa.QaSshConfigComposition.Apply(services, qaSshConfigProfile);
        }
#endif
        services.AddSingleton<SshConnectionService>();
        services.AddSingleton<ISshConnectionService>(sp => sp.GetRequiredService<SshConnectionService>());
        services.AddSingleton<ILinuxMetricsRemoteSource>(sp => sp.GetRequiredService<SshConnectionService>());
        services.AddSingleton<IMacOsMetricsRemoteSource>(sp => sp.GetRequiredService<SshConnectionService>());
        services.AddSingleton<IWorkloadRemoteSource>(sp => sp.GetRequiredService<SshConnectionService>());
        services.AddSingleton<LinuxMetricsCollector>();
        services.AddSingleton<MacOsMetricsCollector>();
        services.AddSingleton<IServerMetricsCollector, MetricsCollectorRouter>();
        services.AddSingleton<IServerMetricsStore, ServerMetricsStore>();

        // M16.1 generic seams. One history generation for every composition: clear/reset advances it, and late
        // remote-probe results of an older generation are dropped. The scheduler holds the composed remote probes
        // (none in this repository, so a poll runs exactly the built-in commands).
        services.AddSingleton<HistoryGeneration>();
        // Which watched-only probes a page has on screen now (ADR-027 §1): the scheduler reads it, a page holds it.
        services.AddSingleton<RemoteProbeWatch>();

        // M10 local history. Default: unavailable. The real stack (in the non-QA branch
        // below) or a QA harness overrides this registration; every composition can resolve
        // these so the History UI degrades to "unavailable" gracefully.
        services.AddSingleton<IServerHistoryQueryService, NullServerHistoryQueryService>();
        services.AddSingleton<IHistoryMaintenanceService, NullHistoryMaintenanceService>();
        // SVA-18: without the History module a removal has no history to delete.
        services.AddSingleton<IServerHistoryRemoval, NullServerHistoryRemoval>();
        // UI.5: the history confirmations are a view service, separate from the (UI-free) maintenance service.
        services.AddSingleton<IHistoryMaintenanceInteraction, HistoryMaintenanceDialogService>();

        // M11 workloads. Default: an empty store + inert refresh, so the Workloads UI resolves
        // in every composition. The real collector service (non-QA branch) or the QA harness
        // overrides the refresh coordinator (and pre-populates the store).
        services.AddSingleton<IServerWorkloadStore, InMemoryServerWorkloadStore>();
        services.AddSingleton<IWorkloadRefreshCoordinator, NullWorkloadRefreshCoordinator>();

        // M7 discovery. Default: nothing is ever suggested. This closes the one gap M14.0 found - Discovery
        // was the only already-isolated capability without an inert default, even though both the Dashboard
        // and Settings view-models require the service. Every composition today (the real one and all seven
        // Debug QA harnesses) registers its own later and therefore overrides this, so it changes nothing
        // that is observable now; it exists so a composition that omits the Discovery module degrades to
        // "no suggestions" instead of failing to build the container.
        services.AddSingleton<IServerDiscoveryService, NullServerDiscoveryService>();

        // M14.1 feature catalog. Default: nothing composed, in the same idiom as the inert defaults above,
        // so IFeatureCatalog resolves in every composition. The non-QA branch replaces it with the catalog
        // that records what was ACTUALLY registered.
        services.AddSingleton<IFeatureCatalog>(FeatureCatalog.Empty);

        // M15.4a shell contributions. Default: none, in the same idiom, so the sidebar and the Settings page resolve
        // the host in every composition and show exactly their built-in items. The non-QA branch replaces the list
        // with what the COMPOSED modules contribute; the host turns it into views on the UI thread.
        services.AddSingleton(ShellContributions.Empty);
        services.AddSingleton<ShellContributionHost>();

        // UI.4 D-UI4-PRIORITY: ONE MonitoringOptions for the engine and the overview, so the priority problem uses
        // exactly the engine's thresholds (no second copy of the rule). Same values as the previous options: null, but a
        // distinct instance from MonitoringOptions.Default, so a consumer that silently falls back to the default is
        // detectable (counterproof M8, Ui4CompositionTests).
        services.AddSingleton(new MonitoringOptions());

        // Automatic monitoring. One instance backs the IMonitoringEngine facade and
        // the hosted-service lifecycle, so the app starts/stops a single engine.
        // The Debug-only QA harnesses (--qa-health, --qa-discovery) replace the data plane
        // with inert in-memory doubles instead, so no SSH/scheduling/persistence runs.
#if DEBUG
        var qaHealth = Qa.QaHealthComposition.IsRequested();
        var qaDiscovery = Qa.QaDiscoveryComposition.IsRequested();
        var qaNotifications = Qa.QaNotificationComposition.IsRequested();
        var qaCompact = Qa.QaCompactComposition.IsRequested();
        var qaHistory = Qa.QaHistoryComposition.IsRequested();
        var qaWorkloads = Qa.QaWorkloadsComposition.IsRequested();
        var qaScreenshot = Qa.QaStoreScreenshotComposition.IsRequested();
        var qaProxyJump = Qa.QaProxyJumpComposition.IsRequested();
        var qaOverview = Qa.QaOverviewComposition.IsRequested();
        var qaEditor = Qa.QaEditorComposition.IsRequested();
        var qaMode = Qa.QaStartupIsolation.IsHarnessLaunch();
        if (qaMode)
        {
            // UI.3 gate 1A: re-root every production data path, the credential store and the SSH sources BEFORE the
            // harness composition, so a harness that brings its own directory (--qa-proxyjump-dir) still wins.
            Qa.QaStartupIsolation.Apply(
                services,
                Qa.QaStartupIsolation.DefaultRoot(),
                rerootSshProfile: Qa.QaSshConfigComposition.RequestedProfile() is null);
        }
#else
        const bool qaMode = false;
#endif
        if (!qaMode)
        {
            // The empty public extension point. Nothing in this repository implements it, so the C# compiler
            // removes this call outright - the Community binary does not even contain the call site. The
            // CLASSIC partial form (no accessibility modifier, void return, no out parameter) is what keeps
            // the implementation optional; declared any other way the implementation becomes MANDATORY and a
            // public clone would stop compiling.
            //
            // The hook receives a FRESH list that holds only what it adds. It never sees the Community
            // modules, so it cannot remove, replace or reorder them; ComposeFeatures owns that list.
            var commercialModules = new List<IFeatureModule>();
            IEntitlementProvider? commercialEntitlements = null;
            AddCommercialComposition(commercialModules, ref commercialEntitlements);

            // M15.4a: the second empty extension point, for composition-supplied contributions. Same classic partial
            // form, so with no implementation the compiler removes the call. It is handed FRESH lists (Settings
            // sections, unlisted pages, links) and nothing else: no service collection, catalog or provider, so it
            // cannot add a capability, a feature or a service. ComposeFeatures appends them after the composed modules'.
            var suppliedSettingsSections = new List<ShellContribution>();
            var suppliedUnlistedPages = new List<ShellContribution>();
            var suppliedLinks = new List<ShellLink>();
            AddCommercialContributions(suppliedSettingsSections, suppliedUnlistedPages, suppliedLinks);

            // The result's Skipped list is provably empty in this repository: it can only receive a module
            // that declares RequiresEntitlement, and none does. A build that supplies such modules owns
            // reporting what it skipped - the result carries the reason rather than swallowing it.
            _ = ComposeFeatures(
                services, commercialModules, commercialEntitlements, suppliedSettingsSections, suppliedUnlistedPages, suppliedLinks);

            // HAZARD, deliberate: the composite below resolves one recorder from EACH of three modules, so
            // those three are all-or-nothing by construction. It is safe today because all four modules are
            // unconditional. Making any of them optional without first giving the composite a way to cope
            // with a missing observer would turn this into a startup failure, not a degraded feature.
            // Fan-out: the engine sees a single observer; history (M10), workloads (M11), and the
            // M13 widget snapshot all ride the cycle, each isolated from the others (§38). History
            // is first so its behavior is unchanged; the widget recorder is last of the built-in three.
            // Additional cycle observers (ADR-027 §5) come after them; none is registered here.
            services.AddSingleton<IMonitoringCycleObserver>(sp => CompositeMonitoringCycleObserver.Create(
                new IMonitoringCycleObserver[]
                {
                    sp.GetRequiredService<HistoryRecorder>(),
                    sp.GetRequiredService<WorkloadCadenceObserver>(),
                    sp.GetRequiredService<WidgetSnapshotRecorder>()
                },
                sp.GetServices<MonitoringCycleObserverRegistration>(),
                sp.GetRequiredService<ILogger<CompositeMonitoringCycleObserver>>()));

            services.AddSingleton<IServerMonitoringStateStore, ServerMonitoringStateStore>();
            services.AddSingleton(sp => RemoteProbeComposition.CreateScheduler(
                sp.GetServices<IRemoteProbe>(),
                sp.GetRequiredService<HistoryGeneration>(),
                sp.GetRequiredService<ILogger<RemoteProbeScheduler>>(),
                sp.GetRequiredService<RemoteProbeWatch>()));
            // Registered one-argument reads, run once on request in their own session; none is registered here.
            services.AddSingleton<IRemoteReadRunner>(sp => RemoteProbeComposition.CreateReadRunner(
                sp.GetServices<IRemoteRead>(),
                sp.GetRequiredService<RemoteProbeScheduler>(),
                sp.GetRequiredService<IServerService>(),
                sp.GetRequiredService<IServerWorkloadStore>(),
                sp.GetRequiredService<SshConnectionService>(),
                sp.GetRequiredService<ILogger<RemoteReadRunner>>()));
            // User-started remote actions (ADR-035), run only with a gesture from a click; none is registered here.
            services.AddSingleton(_ => new RemoteActionGestures());
            services.AddSingleton<IRemoteActionRunner>(sp => RemoteProbeComposition.CreateActionRunner(
                sp.GetServices<IRemoteAction>(),
                sp.GetRequiredService<RemoteActionGestures>(),
                sp.GetRequiredService<IServerService>(),
                sp.GetRequiredService<IServerWorkloadStore>(),
                sp.GetRequiredService<SshConnectionService>(),
                sp.GetRequiredService<ILogger<RemoteActionRunner>>()));
            services.AddSingleton(sp => new MonitoringEngine(
                sp.GetRequiredService<IServerService>(),
                sp.GetRequiredService<IServerMetricsStore>(),
                sp.GetRequiredService<IServerMonitoringStateStore>(),
                sp.GetRequiredService<ILogger<MonitoringEngine>>(),
                timeProvider: null,
                // The one MonitoringOptions instance (registered above): the overview's priority rule reads the very
                // thresholds the engine derives health from (D-UI4-PRIORITY).
                options: sp.GetRequiredService<MonitoringOptions>(),
                cycleObserver: sp.GetRequiredService<IMonitoringCycleObserver>(),
                probeScheduler: sp.GetRequiredService<RemoteProbeScheduler>()));
            services.AddSingleton<IMonitoringEngine>(sp => sp.GetRequiredService<MonitoringEngine>());
        }
#if DEBUG
        else if (qaHealth)
        {
            Qa.QaHealthComposition.Apply(services);
        }
        else if (qaNotifications)
        {
            Qa.QaNotificationComposition.Apply(services);
        }
        else if (qaCompact)
        {
            Qa.QaCompactComposition.Apply(services);
        }
        else if (qaHistory)
        {
            Qa.QaHistoryComposition.Apply(services);
        }
        else if (qaWorkloads)
        {
            Qa.QaWorkloadsComposition.Apply(services);
        }
        else if (qaScreenshot)
        {
            Qa.QaStoreScreenshotComposition.Apply(services);
        }
        else if (qaOverview)
        {
            // UI.4 Visão geral / Servidores; throws for an unknown --qa-overview-scenario (refused, never another one).
            Qa.QaOverviewComposition.Apply(services);
        }
        else if (qaEditor)
        {
            // UI.7 B-23: real server/profile/trust services on the QA root, scripted SSH; throws for a malformed launch.
            Qa.QaEditorComposition.Apply(services);
        }
        else if (qaProxyJump)
        {
            // Throws when --qa-proxyjump-dir is missing: the mode is refused, never pointed at the real profile.
            Qa.QaProxyJumpComposition.Apply(services, Qa.QaProxyJumpComposition.RequiredDirectory());
        }
        else
        {
            Qa.QaDiscoveryComposition.Apply(services);
        }

        // M14.6 Addendum 2: every Debug harness resolves the backup service. Harnesses that do not isolate the whole
        // data plane get the real engine over a per-process temp directory and an in-memory credential store; the
        // proxy-jump harness is already fully isolated (its paths + in-memory store) and keeps the real wiring.
        if ((qaMode && !qaProxyJump) || Qa.QaSshConfigComposition.RequestedProfile() is not null)
        {
            Qa.QaBackupComposition.ApplyIsolated(services, Qa.QaBackupComposition.DefaultDirectory());
        }

        // REL.0D: --qa-system-culture <name> - the real language service reads <name> as the Windows UI culture (the
        // legacy language hint and "Use system language" without touching the user's Windows language).
        if (qaMode && Qa.QaSystemCultureComposition.RequestedCulture() is { } qaSystemCulture)
        {
            Qa.QaSystemCultureComposition.Apply(services, qaSystemCulture);
        }
#endif

        // Hosted-service order is deliberate. The alert observer is live before M6 can
        // publish its first state; reverse shutdown stops M7/M6 before alert delivery and
        // notification registration. Tray is stopped last, with an earlier UI-thread
        // cleanup from MainWindow.Closed for the normal Exit path.
        services.AddHostedService(sp => sp.GetRequiredService<TrayService>());
        services.AddHostedService(sp => sp.GetRequiredService<WindowsAppNotificationService>());
        services.AddHostedService(sp => sp.GetRequiredService<ServerAlertCoordinator>());
        if (!qaMode)
        {
            // Registered before the engine so, on reverse-order shutdown, the writer stops
            // AFTER the engine stops producing and can drain the last samples (ADR-015 §9).
            services.AddHostedService(sp => sp.GetRequiredService<HistoryWriterService>());
            // Before the engine so, on reverse-order shutdown, the workload collector stops
            // AFTER the engine stops producing cycle signals and can drain what remains (§38).
            services.AddHostedService(sp => sp.GetRequiredService<WorkloadCollectorService>());
            services.AddHostedService(sp => sp.GetRequiredService<MonitoringEngine>());
            services.AddHostedService(sp => sp.GetRequiredService<ServerDiscoveryService>());
        }
#if DEBUG
        else if (qaNotifications)
        {
            // Registered last so the real alert coordinator has already captured the
            // in-memory Healthy baseline before the deterministic sequence begins.
            services.AddHostedService(sp =>
                sp.GetRequiredService<Qa.QaNotificationSequenceService>());
        }
        else if (qaCompact && Qa.QaCompactComposition.TickerRequested())
        {
            // UI.8 §3: the deterministic compact ticker publishes through the real state store, last, like a cycle would.
            services.AddHostedService(sp => sp.GetRequiredService<Qa.QaCompactTicker>());
        }
#endif

        // M14.6 backup and restore UI. IConfigurationBackupService itself is registered with the engine.
        services.AddSingleton<IBackupFilePicker, BackupFilePicker>();
        services.AddSingleton<IBackupRestoreInteraction, BackupRestoreDialogService>();
        services.AddSingleton<BackupRestoreViewModel>();

        // SVA-40: "Licenças de terceiros" in the About card - the packaged notices file, read locally when it opens.
        services.AddSingleton<ThirdPartyNoticesReader>();
        services.AddSingleton<ThirdPartyLicensesDialogService>();

        // UI.5 fix round 4 (Boss): the notice / toast owners REQUIRE a clock; production passes the system clock
        // explicitly, here. TRY-add: a QA harness that fixed the presentation clock has already registered it above
        // (QaOverviewComposition runs earlier in this method) and must keep winning (runtime smoke: "Há 8 segundos").
        services.TryAddSingleton(PresentationClock.System);
        services.AddSingleton<DashboardViewModel>();
        // UI.8: the Compact window's presentation - a view over the singleton dashboard's cards (no engine, no store).
        services.AddSingleton<CompactPresentationViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<DashboardPage>();
        services.AddSingleton<SettingsPage>();
        // UI.5 §4: "Dados e servidores", the second Settings sub-page; a singleton like SettingsPage, sharing its VMs.
        services.AddSingleton<SettingsDataPage>();
        // UI.4/UI.5: the Servidores directory and the Server Detail page (D-UI4-DETAIL) are per-visit views over the
        // singleton dashboard's cards: fresh page/VM each navigation, disposed on Unloaded.
        services.AddTransient<ServersViewModel>();
        services.AddTransient<ServersPage>();
        services.AddTransient<ServerDetailViewModel>();
        // UI.5: where focus returns on the next Detail page after Histórico / Serviços e containers (taken once).
        services.AddSingleton<ServerDetailReturnFocus>();
        // UI.5 Boss B2 answer 1: the one-shot "Servidor ocultado / removido" notice the Detail hands to Servidores.
        services.AddSingleton<ServersReturnNotice>();
        services.AddTransient<ServerDetailPage>();
        // UI.7 B-1: the server editor page is per visit (fresh, never cached, disposed by navigation when replaced).
        services.AddTransient<ServerEditorPage>();
        // History is opened per-server, so a fresh page/VM each navigation (disposed on Unloaded).
        services.AddTransient<HistoryViewModel>();
        services.AddTransient<HistoryPage>();
        // Workloads (M11) mirror History: opened per-server, fresh page/VM each navigation.
        services.AddTransient<WorkloadsViewModel>();
        services.AddTransient<WorkloadsPage>();
        // M16: the shell's page around a contributed server page, per visit like the pages above.
        services.AddTransient<ServerExtensionPage>();
        services.AddSingleton<ShellViewModel>();
        services.AddSingleton<IServerLoadStatusSource>(sp => (IServerLoadStatusSource)sp.GetRequiredService<IServerService>());
        services.AddSingleton(sp => new OnboardingActions(sp.GetRequiredService<DashboardViewModel>().AddServerCommand,
            sp.GetRequiredService<DashboardViewModel>().ImportFromSshCommand));
        services.AddSingleton<OnboardingViewModel>();
        services.AddSingleton<ActivationLatch>();
        services.AddTransient<MainWindow>();
#if DEBUG
        // Debug-only QA: --qa-backup <scenario> swaps the backup engine and its file pickers for in-memory
        // doubles. Last, so it wins over the real registrations wherever they are made.
        if (Qa.QaBackupScenarioComposition.RequestedScenario() is { } qaBackupScenario)
        {
            Qa.QaBackupScenarioComposition.Apply(services, qaBackupScenario);
        }
#endif
    }

    /// <summary>
    /// Composes the Community capabilities, then any supplied commercial modules, and registers the
    /// resulting catalog. The composition root calls this exactly once.
    /// <para>
    /// M14.1 feature composition (ADR-020). The four capabilities that were already isolated behind inert
    /// defaults are composed as explicit modules. Each module holds exactly the AddSingleton calls that used
    /// to be written inline in the root, so the set of service descriptors is unchanged.
    /// </para>
    /// <para>
    /// The Community list is a LITERAL built here, and it is composed FIRST. Nothing is discovered - no
    /// assembly scan, no directory probe, no type resolution by name. That is the security boundary recorded
    /// as M14-MOD-1: a dynamically loaded assembly would hold full in-process authority over SSH, the
    /// Credential Manager and the host-key trust store, and in the unpackaged build the application
    /// directory is not protected. <paramref name="commercialModules"/> is appended after it and can neither
    /// remove nor reorder a Community module in this list. It cannot shadow a Community capability either:
    /// reusing a Community feature id throws in <see cref="FeatureComposition.Compose"/>, and so does an
    /// entitlement-requiring module that removes, replaces or reorders an existing registration, registers a
    /// service type that is already registered, or registers an entitlement provider (R8).
    /// </para>
    /// <para>
    /// Every module in <paramref name="commercialModules"/> must declare RequiresEntitlement. One declared
    /// unconditional would bypass both the entitlement question and the R8 check, so it is rejected with an
    /// <see cref="InvalidOperationException"/> naming its feature id. That validation runs before anything is
    /// composed, so a rejected input registers nothing.
    /// </para>
    /// <para>
    /// Every Community module declares RequiresEntitlement = false, so FeatureComposition registers them
    /// WITHOUT consulting any provider - including <paramref name="commercialEntitlements"/>. That is the
    /// binding condition on the human classification M14-ENT-1: entitlement may gate the availability of
    /// commercial functionality and nothing else. When no provider is supplied the Community provider is
    /// used, which grants nothing, so a conditional module is skipped rather than composed.
    /// </para>
    /// <para>
    /// The provider is handed to the composition and then dropped. It is deliberately NOT registered in the
    /// container, so nothing downstream can consult it.
    /// </para>
    /// </summary>
    internal static FeatureCompositionResult ComposeFeatures(
        IServiceCollection services,
        IReadOnlyList<IFeatureModule> commercialModules,
        IEntitlementProvider? commercialEntitlements,
        IReadOnlyList<ShellContribution>? suppliedSettingsSections = null,
        IReadOnlyList<ShellContribution>? suppliedUnlistedPages = null,
        IReadOnlyList<ShellLink>? suppliedLinks = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(commercialModules);

        // Validated before anything is composed, so a rejected input registers nothing.
        foreach (var module in commercialModules)
        {
            ArgumentNullException.ThrowIfNull(module);
            if (!module.Descriptor.RequiresEntitlement)
            {
                throw new InvalidOperationException(
                    $"Feature '{module.Descriptor.Id}' is supplied as a commercial module but does not require " +
                    "entitlement. Commercial modules must declare RequiresEntitlement.");
            }
        }

        var modules = new List<IFeatureModule>
        {
            new HistoryFeatureModule(),
            new WorkloadsFeatureModule(),
            new WidgetSnapshotFeatureModule(),
            new DiscoveryFeatureModule()
        };
        modules.AddRange(commercialModules);

        var composition = FeatureComposition.Compose(
            services,
            modules,
            commercialEntitlements ?? CommunityEntitlementProvider.Instance);
        services.AddSingleton<IFeatureCatalog>(composition.Catalog);

        // Only composed modules contributed (same gate as their services); the provider itself is still not registered.
        // Composition-supplied Settings sections come AFTER the composed ones, so the shell's single arrangement (first
        // id wins, built-in ids rejected, then Order and Id) lets every composed contribution win a collision; unlisted
        // pages and links come only from here (modules cannot supply them). They add user interface only: nothing else
        // is registered.
        services.AddSingleton(WithSupplied(composition.Contributions, suppliedSettingsSections, suppliedUnlistedPages, suppliedLinks));
        return composition;
    }

    /// <summary>
    /// The composed contributions with the composition-supplied ones: Settings sections after the composed ones, then
    /// the unlisted pages and links (which only the composition supplies). With nothing supplied, the composed ones.
    /// </summary>
    internal static ShellContributions WithSupplied(
        ShellContributions composed,
        IReadOnlyList<ShellContribution>? settingsSections,
        IReadOnlyList<ShellContribution>? unlistedPages = null,
        IReadOnlyList<ShellLink>? links = null)
    {
        ArgumentNullException.ThrowIfNull(composed);
        settingsSections ??= [];
        unlistedPages ??= [];
        links ??= [];
        return settingsSections.Count == 0 && unlistedPages.Count == 0 && links.Count == 0
            ? composed
            : new ShellContributions(
                [.. composed.SettingsSections, .. settingsSections],
                composed.NavigationEntries,
                [.. unlistedPages],
                [.. links],
                composed.ServerDetailSections,
                composed.ServerPages);
    }

    /// <summary>
    /// The one public extension point for out-of-tree feature modules, and it is deliberately empty.
    /// <para>
    /// Nothing in this repository implements it. Because this is the CLASSIC partial form - no accessibility
    /// modifier, <c>void</c> return, no <c>out</c> parameter - the implementation is OPTIONAL, and with none
    /// present the C# compiler removes both the body and the call site entirely. Declared any other way (for
    /// instance <c>public static partial void</c>, or with an <c>out</c> parameter) an implementation becomes
    /// MANDATORY and a public clone of this repository would stop compiling, which is exactly the failure the
    /// dependency rules exist to prevent. That is why the provider travels by <c>ref</c>, initialised to
    /// <c>null</c> by the caller, rather than by <c>out</c> or as a return value.
    /// </para>
    /// <para>
    /// <paramref name="modules"/> starts empty and holds only what the implementation adds; the Community
    /// modules are never passed here. <paramref name="entitlements"/> left <c>null</c> means the Community
    /// provider, which grants nothing.
    /// </para>
    /// <para>
    /// This declaration names no type, assembly or path outside this repository. It is a hook, not a
    /// reference: the Community build has no knowledge of what might implement it, and the dependency
    /// direction stays one-way.
    /// </para>
    /// </summary>
    static partial void AddCommercialComposition(IList<IFeatureModule> modules, ref IEntitlementProvider? entitlements);

    /// <summary>
    /// The extension point for composition-supplied contributions: user interface that a build adds to the shell
    /// without a feature module, and deliberately empty here.
    /// <para>
    /// Same CLASSIC partial form as <see cref="AddCommercialComposition"/>, for the same reason: with no implementation
    /// the compiler removes the body and the call site, and a public clone still compiles. It runs only outside QA
    /// launches, after <see cref="AddCommercialComposition"/>.
    /// </para>
    /// <para>
    /// Every list starts empty. <paramref name="settingsSections"/> are shown as Settings sections, AFTER the composed
    /// modules' sections and through the same arrangement: the first of two equal ids wins (so a composed contribution
    /// always beats a supplied one), a built-in id is rejected, then by order and id. <paramref name="unlistedPages"/> are
    /// pages reached by id only, never listed in the navigation; the shell draws a way back to Settings above them.
    /// <paramref name="links"/> are drawn by the shell's own controls (a Settings card, or at most one entry at the foot
    /// of the navigation) and open a page by id. Each view is created once on the UI thread inside the shell's
    /// try/catch, like any contribution.
    /// </para>
    /// <para>
    /// It receives lists of descriptions and nothing else - no service collection, feature catalog, provider, service
    /// provider or navigation - so it cannot add a capability, a feature or a service; <see cref="ShellContribution.CreateView"/>
    /// takes no arguments either. This declaration names no type, assembly or path outside this repository.
    /// </para>
    /// </summary>
    static partial void AddCommercialContributions(
        IList<ShellContribution> settingsSections, IList<ShellContribution> unlistedPages, IList<ShellLink> links);
}
