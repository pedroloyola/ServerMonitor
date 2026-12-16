using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml;
using Microsoft.Extensions.Time.Testing;
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Fakes;

namespace ServerMonitor.App.Tests.Services;

public sealed class TrayServiceTests
{
    [Fact]
    public async Task RepeatedStart_CreatesOneIconAndOneHandlerSet()
    {
        var harness = new Harness();

        await harness.Service.StartAsync(default);
        await harness.Service.StartAsync(default);
        harness.Icon.RaiseOpen();

        Assert.Equal(1, harness.Icon.StartCount);
        Assert.Equal(1, harness.Window.RestoreCount);
    }

    [Fact]
    public async Task CommandsUseWindowAndRefreshCoordinators()
    {
        var harness = new Harness();
        await harness.Service.StartAsync(default);

        harness.Service.HandleWindowMinimized();
        harness.Icon.RaiseOpen();
        harness.Icon.RaiseSettings();
        harness.Icon.RaiseRefreshAll();
        await harness.Refresh.Called.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // The minimize hide is ASKED FOR, not done: since round 9 it goes through the same guard as the
        // close hide, because the two were identical window mechanics and only one of them was guarded.
        Assert.Equal([TrayGuardedOperation.HideForMinimize], harness.Requested);
        Assert.Equal(0, harness.Window.HideCount);
        Assert.Equal(1, harness.Window.RestoreCount);
        Assert.Equal(1, harness.Window.SettingsCount);
        Assert.Equal(1, harness.Refresh.RefreshCount);
    }

    [Fact]
    public async Task ToggleCompact_FromTray_TogglesModeOnTheOneWindow()
    {
        var harness = new Harness();
        await harness.Service.StartAsync(default);

        harness.Icon.RaiseToggleCompact();

        Assert.Equal(1, harness.Window.ToggleCompactCount);
        // The tray never creates a second window; it only asks the controller to toggle the one.
        Assert.Equal(0, harness.Window.RestoreCount);
    }

    [Fact]
    public async Task RepeatedExit_RequestsTheAuthoritativeExitOnce()
    {
        var harness = new Harness();
        await harness.Service.StartAsync(default);

        harness.Icon.RaiseExit();
        harness.Icon.RaiseExit();

        // "Sair do ServerAlyzer" no longer closes the window and rides Window.Closed (M13 S2 §C): it
        // calls the one authoritative exit, which is what makes the headless exit possible at all.
        Assert.Equal(1, harness.Lifecycle.ExitRequests);
        Assert.Equal(ExitReason.TrayExit, Assert.Single(harness.Lifecycle.ExitReasons));
        Assert.Equal(0, harness.Window.CloseCount);
    }

    [Fact]
    public async Task PrepareForShutdown_DisposesIconSynchronouslyAndIsIdempotent()
    {
        var harness = new Harness();
        await harness.Service.StartAsync(default);

        harness.Service.PrepareForShutdown();
        harness.Service.PrepareForShutdown();
        await harness.Service.StopAsync(default);
        harness.Icon.RaiseOpen();
        harness.Service.HandleWindowMinimized();

        Assert.Equal(1, harness.Icon.SynchronousStopCount);
        Assert.Equal(0, harness.Icon.AsyncStopCount);
        Assert.Equal(1, harness.Window.BeginShutdownCount);
        Assert.Equal(1, harness.Alert.BeginShutdownCount);
        Assert.Equal(1, harness.Refresh.BeginShutdownCount);
        Assert.Equal(1, harness.Refresh.StopCount);
        Assert.Equal(0, harness.Window.RestoreCount);
        Assert.Equal(0, harness.Window.HideCount);
    }

    [Fact]
    public async Task HostStopWithoutWindowClose_UsesAsyncTrayCleanup()
    {
        var harness = new Harness();
        await harness.Service.StartAsync(default);

        await harness.Service.StopAsync(default);
        await harness.Service.StopAsync(default);

        Assert.Equal(0, harness.Icon.SynchronousStopCount);
        Assert.Equal(1, harness.Icon.AsyncStopCount);
        Assert.Equal(1, harness.Refresh.StopCount);
    }

    private sealed class Harness
    {
        public FakeTrayIcon Icon { get; } = new();

        public FakeWindowController Window { get; } = new();

        public FakeRefreshAllCoordinator Refresh { get; } = new();

        public FakeAlertCoordinator Alert { get; } = new();

        public TrayService Service { get; }

        public FakeAppLifecycleController Lifecycle { get; } = new();



        public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 9, 2, 12, 0, 0, TimeSpan.Zero));

        /// <summary>
        /// What the service ASKED for. Since round 9 the minimize hide is a guarded operation, so this
        /// records a request rather than the window recording a hide it was told to do.
        /// </summary>
        public List<TrayGuardedOperation> Requested { get; } = new();

        public Harness(int maxIconAttempts = 1)
        {
            Service = new TrayService(
                Icon,
                Window,
                Requested.Add,
                Refresh,
                Alert,
                Lifecycle,
                NullLogger<TrayService>.Instance,
                Clock,
                maxIconAttempts,
                TimeSpan.FromSeconds(1));
        }
    }

    // ------------------------------------------------- M13 S2-T: the icon object is not the affordance

    /// <summary>
    /// Vigil C2 lives on: a failing icon must not abort startup. What CHANGED with the S2-T split is that
    /// this class no longer decides whether an affordance exists — the icon object being constructed
    /// never proved the shell holds the icon, and that inference is gone. The consequences of not having
    /// an affordance are proved in TrayAffordanceLifecycleTests.
    /// </summary>
    [Fact]
    public async Task A_failing_tray_icon_does_not_abort_startup()
    {
        var harness = new Harness();
        harness.Icon.ThrowOnStart = true;

        var thrown = await Record.ExceptionAsync(() => harness.Service.StartAsync(default));

        Assert.Null(thrown);
        Assert.False(harness.Service.IconObjectCreated);
    }

    [Fact]
    public async Task A_failing_tray_icon_is_retried_before_giving_up()
    {
        var harness = new Harness(maxIconAttempts: 3);
        harness.Icon.ThrowOnStart = true;

        var start = harness.Service.StartAsync(default);
        // The retry delay is on the injected clock, so the wait is deterministic rather than timed.
        while (!start.IsCompleted)
        {
            harness.Clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Yield();
        }

        await start;
        Assert.Equal(3, harness.Icon.StartAttempts);
    }

    /// <summary>
    /// The real adapter can only create the icon on the UI thread, so a retry that resumed anywhere
    /// else was bound to fail. Every attempt must run on the context StartAsync was called on.
    /// </summary>
    [Fact]
    public async Task Every_icon_attempt_runs_on_the_starting_context()
    {
        var harness = new Harness(maxIconAttempts: 3);
        harness.Icon.ThrowOnStart = true;
        var ui = new QueuedSynchronizationContext();

        var start = ui.Run(() => harness.Service.StartAsync(default));
        for (var step = 0; step < 10 && !start.IsCompleted; step++)
        {
            harness.Clock.Advance(TimeSpan.FromSeconds(1));
            ui.RunPending();
        }

        Assert.True(start.IsCompleted);
        await start;
        Assert.Equal(3, harness.Icon.StartContexts.Count);
        Assert.All(harness.Icon.StartContexts, context => Assert.Same(ui, context));
    }

    /// <summary>
    /// An exit that begins during the retry delay has already decided there is no icon to remove. A
    /// retry after that must not create one, or it would outlive the process's way out of it.
    /// </summary>
    [Fact]
    public async Task A_retry_after_shutdown_began_creates_no_icon()
    {
        var harness = new Harness(maxIconAttempts: 2);
        harness.Icon.ThrowOnStart = true;

        var start = harness.Service.StartAsync(default);
        harness.Icon.ThrowOnStart = false;
        harness.Service.PrepareForShutdown();
        while (!start.IsCompleted)
        {
            harness.Clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Yield();
        }

        await start;
        Assert.Equal(1, harness.Icon.StartAttempts);
        Assert.Equal(0, harness.Icon.StartCount);
        Assert.False(harness.Service.IconObjectCreated);
    }

    /// <summary>
    /// An exit that runs re-entrantly from inside Start() — the fail-safe that Establish() can raise —
    /// finds no started icon and removes nothing. The icon must not then be reported as created, and the
    /// start must remove it itself, because nothing else will.
    /// </summary>
    [Fact]
    public async Task An_exit_raised_from_inside_start_leaves_no_icon_behind()
    {
        var harness = new Harness();
        harness.Icon.OnStart = harness.Service.RemoveIconForExit;

        await harness.Service.StartAsync(default);

        Assert.Equal(1, harness.Icon.StartCount);
        Assert.False(harness.Service.IconObjectCreated);
        Assert.Equal(1, harness.Icon.SynchronousStopCount);
    }

    /// <summary>
    /// A window close that runs re-entrantly from inside Start() already stops the adapter outright. The
    /// start sees that and does not stop it a second time.
    /// </summary>
    [Fact]
    public async Task A_shutdown_raised_from_inside_start_stops_the_icon_once()
    {
        var harness = new Harness();
        harness.Icon.OnStart = harness.Service.PrepareForShutdown;

        await harness.Service.StartAsync(default);

        Assert.False(harness.Service.IconObjectCreated);
        Assert.Equal(1, harness.Icon.SynchronousStopCount);
        Assert.Equal(0, harness.Icon.AsyncStopCount);
    }

    /// <summary>
    /// The fail-safe exit that Establish() can raise inside Start() runs the whole exit on the UI thread,
    /// and its drain blocks there until the host's StopAsync, on another thread, has finished. Start() used
    /// to run under the lock that StopAsync needs, so the drain always ran out its bound instead.
    /// </summary>
    [Fact]
    public async Task An_exit_raised_from_inside_start_can_drain_the_host()
    {
        var harness = new Harness();
        var drained = false;
        harness.Icon.OnStart = () =>
        {
            harness.Service.RemoveIconForExit();
            drained = Task.Run(() => harness.Service.StopAsync(default)).Wait(TimeSpan.FromSeconds(5));
        };

        await harness.Service.StartAsync(default);

        Assert.True(drained);
        Assert.Equal(1, harness.Refresh.StopCount);
        Assert.False(harness.Service.IconObjectCreated);
        Assert.Equal(1, harness.Icon.SynchronousStopCount);
        Assert.Equal(0, harness.Icon.AsyncStopCount);
    }

    /// <summary>
    /// The host stopping on its own thread while Start() is still inside the native call sees no started
    /// icon, so it schedules no cleanup. The icon that call then creates is removed by the start.
    /// </summary>
    [Fact]
    public async Task A_host_stop_during_start_leaves_no_icon_behind()
    {
        var harness = new Harness();
        Task? stop = null;
        harness.Icon.OnStart = () =>
        {
            stop = Task.Run(() => harness.Service.StopAsync(default));
            stop.Wait(TimeSpan.FromSeconds(5));
        };

        await harness.Service.StartAsync(default);
        await stop!;

        Assert.False(harness.Service.IconObjectCreated);
        Assert.Equal(1, harness.Icon.SynchronousStopCount);
        Assert.Equal(0, harness.Icon.AsyncStopCount);
    }

    /// <summary>Stands in for the UI thread: posted work runs only when the test pumps it.</summary>
    private sealed class QueuedSynchronizationContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _pending = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_pending)
            {
                _pending.Enqueue((d, state));
            }
        }

        public T Run<T>(Func<T> action)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                return action();
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }

        public void RunPending() => Run(() =>
        {
            while (true)
            {
                (SendOrPostCallback Callback, object? State) next;
                lock (_pending)
                {
                    if (!_pending.TryDequeue(out next))
                    {
                        return 0;
                    }
                }

                next.Callback(next.State);
            }
        });
    }

    /// <summary>
    /// Creating the object is reported as exactly that — diagnostic, never an affordance signal. The
    /// difference is the whole point of the split: only S2-T can say the shell holds the icon.
    /// </summary>
    [Fact]
    public async Task A_created_icon_object_is_diagnostic_only()
    {
        var harness = new Harness();

        await harness.Service.StartAsync(default);

        Assert.True(harness.Service.IconObjectCreated);
        Assert.DoesNotContain(
            typeof(TrayService).GetProperties(),
            property => property.Name is "CanEnterBackground" or "ExitAffordanceDegraded");
    }

    /// <summary>Vigil C3: the icon is removed by the committed exit, and only then.</summary>
    [Fact]
    public async Task The_icon_is_removed_only_by_the_committed_exit()
    {
        var harness = new Harness();
        await harness.Service.StartAsync(default);
        Assert.Equal(0, harness.Icon.StopCount);

        harness.Service.RemoveIconForExit();
        harness.Service.RemoveIconForExit();

        Assert.Equal(1, harness.Icon.StopCount);
        Assert.False(harness.Service.IconObjectCreated);
    }

    private sealed class FakeTrayIcon : ITrayIconAdapter
    {
        public event EventHandler? OpenRequested;
        public event EventHandler? RefreshAllRequested;
        public event EventHandler? ToggleCompactRequested;
        public event EventHandler? SettingsRequested;
        public event EventHandler? ExitRequested;

        public int StartCount { get; private set; }
        public int StartAttempts { get; private set; }
        public int SynchronousStopCount { get; private set; }
        public int AsyncStopCount { get; private set; }

        /// <summary>Shell_NotifyIcon failing, which is what §K is about.</summary>
        public bool ThrowOnStart { get; set; }

        public int StopCount => SynchronousStopCount;

        public List<SynchronizationContext?> StartContexts { get; } = new();

        /// <summary>Runs inside Start() once the icon exists, as Establish() does in the real adapter.</summary>
        public Action? OnStart { get; set; }

        public void Start()
        {
            StartAttempts++;
            StartContexts.Add(SynchronizationContext.Current);
            if (ThrowOnStart)
            {
                throw new InvalidOperationException("the notification area is unavailable");
            }

            StartCount++;
            OnStart?.Invoke();
        }
        public void StopSynchronously() => SynchronousStopCount++;
        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            AsyncStopCount++;
            return Task.CompletedTask;
        }

        public void RaiseOpen() => OpenRequested?.Invoke(this, EventArgs.Empty);
        public void RaiseToggleCompact() => ToggleCompactRequested?.Invoke(this, EventArgs.Empty);
        public void RaiseRefreshAll() => RefreshAllRequested?.Invoke(this, EventArgs.Empty);
        public void RaiseSettings() => SettingsRequested?.Invoke(this, EventArgs.Empty);
        public void RaiseExit() => ExitRequested?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeWindowController : IApplicationWindowController
    {
        public bool IsAttached => true;
        public int HideCount { get; private set; }
        public int RestoreCount { get; private set; }

        /// <summary>False models a headless process whose window cannot be created at all.</summary>
        public bool CanMaterialize { get; set; } = true;
        public int SettingsCount { get; private set; }
        public int CloseCount { get; private set; }
        public int BeginShutdownCount { get; private set; }

        public int ToggleCompactCount { get; private set; }

        public void Attach(Window window) { }

        public bool IsMaterialized => CanMaterialize && (RestoreCount > 0 || OpenBackgroundSettingsCount > 0);

        public void AttachWindowFactory(Func<Window> factory) { }

        public void HideToBackground() => HideToBackgroundCount++;

        public int HideToBackgroundCount { get; private set; }

        public void OpenBackgroundSettings()
        {
            OpenBackgroundSettingsCount++;
            BackgroundSettingsOpened?.Invoke();
        }

        public int OpenBackgroundSettingsCount { get; private set; }
        public void HideForMinimize() => HideCount++;
        public void RestoreAndActivate() => RestoreCount++;

        public void RestoreAndActivateStandard() { }

        public event Action? BackgroundSettingsOpened;
        public void OpenSettings() => SettingsCount++;
        public void ToggleCompactMode() => ToggleCompactCount++;
        public void RequestClose() => CloseCount++;
        public void BeginShutdown() => BeginShutdownCount++;
    }

    private sealed class FakeRefreshAllCoordinator : IRefreshAllCoordinator
    {
        public TaskCompletionSource Called { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int RefreshCount { get; private set; }
        public int BeginShutdownCount { get; private set; }
        public int StopCount { get; private set; }

        public Task<RefreshAllResult> RefreshAllAsync(CancellationToken cancellationToken = default)
        {
            RefreshCount++;
            Called.TrySetResult();
            return Task.FromResult(new RefreshAllResult(0, 0, 0));
        }

        public void BeginShutdown() => BeginShutdownCount++;

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            StopCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeAlertCoordinator : IServerAlertCoordinator
    {
        public int BeginShutdownCount { get; private set; }

        public void BeginShutdown() => BeginShutdownCount++;

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
