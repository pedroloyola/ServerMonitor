using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Fakes;
using ServerMonitor.App.ViewModels;
using ServerMonitor.App.Windowing;
using ServerMonitor.Core.Interfaces;

namespace ServerMonitor.App.Tests.ViewModels;

/// <summary>
/// SVA-66 (owner decision, 2026-12-22, H-UI6-2): exactly two actions are remembered on this device - "Not now" on any
/// step and "Explore first" on step 3. Every other way the welcome screen closes (Start, Continue, Back, Add server,
/// Import from SSH, navigation, activation, Dispose) is for this process only and writes nothing. A "next start" is a
/// new <see cref="OnboardingViewModel"/> over the same store. Files live in a per-test temp folder, never the real one.
/// </summary>
public sealed class OnboardingDismissalTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sm-onboarding-dismissal-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    // ---- The two actions that save --------------------------------------------------------------------------------

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task NotNow_OnAnyStep_IsSaved_AndTheNextStartStaysHidden(int step)
    {
        var first = Start(JsonStore(), out _);
        await first.OnMainWindowShownAsync(true);
        Assert.True(first.IsVisible);
        for (var i = 1; i < step; i++) first.Advance();
        Assert.Equal(step, first.Step);

        first.DismissAndRemember();

        Assert.False(first.IsVisible);
        Assert.True(File.Exists(FilePath));
        var next = Start(JsonStore(), out _);
        await next.OnMainWindowShownAsync(true);
        Assert.False(next.IsVisible);
    }

    [Fact]
    public async Task ExploreFirst_OnStepThree_IsSaved_AndTheNextStartStaysHidden()
    {
        var first = Start(JsonStore(), out var editor);
        await first.OnMainWindowShownAsync(true);
        first.Advance(); // Start
        first.Advance(); // Continue
        Assert.Equal(3, first.Step);
        Assert.False(File.Exists(FilePath));

        first.Advance(); // Explore first

        Assert.False(first.IsVisible);
        Assert.Equal(0, editor.Adds + editor.Imports);
        Assert.True(File.Exists(FilePath));
        var next = Start(JsonStore(), out _);
        await next.OnMainWindowShownAsync(true);
        Assert.False(next.IsVisible);
    }

    // ---- Everything else saves nothing ----------------------------------------------------------------------------

    [Fact]
    public async Task StartContinueAndBack_SaveNothing()
    {
        var store = new FakeOnboardingDismissalStore();
        var vm = Start(store, out _);
        await vm.OnMainWindowShownAsync(true);

        vm.Advance(); vm.Back(); vm.Advance(); vm.Advance(); vm.Back(); vm.Advance();

        Assert.Equal(3, vm.Step);
        Assert.True(vm.IsVisible);
        Assert.Equal(0, store.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddServerAndImportFromSsh_SaveNothing_AndTheNextStartShowsTheScreenAgain(bool import)
    {
        var store = new FakeOnboardingDismissalStore();
        var vm = Start(store, out var editor);
        await vm.OnMainWindowShownAsync(true);
        vm.Advance(); vm.Advance();

        await (import ? vm.ImportFromSshCommand : vm.AddServerCommand).ExecuteAsync();

        Assert.Equal(import ? 0 : 1, editor.Adds);
        Assert.Equal(import ? 1 : 0, editor.Imports);
        Assert.False(vm.IsVisible);
        Assert.Equal(0, store.Writes);
        var next = Start(store, out _);
        await next.OnMainWindowShownAsync(true);
        Assert.True(next.IsVisible);
    }

    [Fact]
    public async Task NavigationAway_SavesNothing()
    {
        var store = new FakeOnboardingDismissalStore();
        var vm = Start(store, out _, out var navigation);
        await vm.OnMainWindowShownAsync(true);

        navigation.GoToSettings();

        Assert.False(vm.IsVisible);
        Assert.Equal(0, store.Writes);
        await AssertNextStartShows(store);
    }

    [Fact]
    public async Task Activation_SavesNothing()
    {
        var store = new FakeOnboardingDismissalStore();
        var vm = Start(store, out _);
        await vm.OnMainWindowShownAsync(true);

        vm.SuppressForActivation();
        vm.RecordActivation();

        Assert.False(vm.IsVisible);
        Assert.Equal(0, store.Writes);
        await AssertNextStartShows(store);
    }

    [Fact]
    public async Task DisposeOrClosingWithoutNotNow_SavesNothing()
    {
        var store = new FakeOnboardingDismissalStore();
        var vm = Start(store, out _);
        await vm.OnMainWindowShownAsync(true);
        Assert.True(vm.IsVisible);

        vm.Dispose();
        vm.Dismiss();

        Assert.Equal(0, store.Writes);
        await AssertNextStartShows(store);
    }

    [Fact]
    public async Task NotNow_WhileTheScreenIsHidden_SavesNothing()
    {
        var store = new FakeOnboardingDismissalStore();
        var vm = Start(store, out _);
        vm.DismissAndRemember(); // before the window was shown
        vm.Advance(); vm.Advance(); vm.Advance();
        await vm.OnMainWindowShownAsync(false); // an activation start: never visible
        vm.DismissAndRemember();

        Assert.Equal(0, store.Writes);
    }

    // ---- A remembered choice --------------------------------------------------------------------------------------

    [Fact]
    public async Task ARememberedChoice_KeepsTheScreenHidden_WithNoServers_InEveryWindowMode()
    {
        // The choice is independent of the server list: NotFound (no servers at all, or all of them removed) still hides it.
        var store = new FakeOnboardingDismissalStore(dismissed: true);
        var vm = Start(store, out _, status: ServerLoadStatus.NotFound);

        await vm.OnMainWindowShownAsync(true);
        vm.SetWindowMode(WindowMode.Compact);
        vm.SetWindowMode(WindowMode.Standard);

        Assert.False(vm.IsVisible);
        Assert.Equal(1, store.Reads);
        Assert.Equal(0, store.Writes);
    }

    [Fact]
    public async Task AFailedWrite_StillClosesTheScreenForThisSession()
    {
        var store = new FakeOnboardingDismissalStore { FailWrites = true };
        var vm = Start(store, out _);
        await vm.OnMainWindowShownAsync(true);

        vm.DismissAndRemember();

        Assert.False(vm.IsVisible);
        Assert.Equal(1, store.Writes);
        await vm.OnMainWindowShownAsync(true);
        Assert.False(vm.IsVisible);
        await AssertNextStartShows(store);
    }

    [Fact]
    public async Task AWriteThatThrows_IsLoggedByTypeOnly_AndTheScreenStillCloses()
    {
        var store = new FakeOnboardingDismissalStore { ThrowOnWrite = new InvalidOperationException(@"C:\Users\someone\secret-host") };
        var log = new RecordingLogger();
        var vm = Start(store, out _, logger: log);
        await vm.OnMainWindowShownAsync(true);

        vm.DismissAndRemember();

        Assert.False(vm.IsVisible);
        var message = Assert.Single(log.Messages);
        Assert.Contains(nameof(InvalidOperationException), message);
        Assert.DoesNotContain("someone", message);
    }

    [Fact]
    public async Task AReadThatThrows_ReadsAsNotDismissed_IsLoggedByTypeOnly_AndNeverStopsTheStart()
    {
        var store = new FakeOnboardingDismissalStore(dismissed: true) { ThrowOnRead = new InvalidOperationException(@"C:\Users\someone") };
        var log = new RecordingLogger();
        var vm = Start(store, out _, logger: log);

        await vm.OnMainWindowShownAsync(true);

        Assert.True(vm.IsVisible);
        var message = Assert.Single(log.Messages);
        Assert.Contains(nameof(InvalidOperationException), message);
        Assert.DoesNotContain("someone", message);
    }

    // ---- Timing: the read happens before the first visibility decision -------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASlowRead_IsWaitedFor_SoTheScreenNeverShowsAndThenDisappears(bool remembered)
    {
        var store = new FakeOnboardingDismissalStore(remembered) { ReadGate = new TaskCompletionSource() };
        var vm = Start(store, out _);
        var shownChanges = 0;
        vm.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(OnboardingViewModel.IsVisible) && vm.IsVisible) shownChanges++; };

        var load = vm.OnMainWindowShownAsync(true);
        await Task.Delay(50);
        // The diagnosis is done (NotFound), the stored choice is not known yet: nothing may show it meanwhile.
        vm.SetWindowMode(WindowMode.Compact);
        vm.SetWindowMode(WindowMode.Standard);
        Assert.False(vm.IsVisible);
        Assert.Null(vm.LoadStatus);
        store.ReadGate.SetResult();
        await load;

        Assert.Equal(!remembered, vm.IsVisible);
        Assert.Equal(remembered ? 0 : 1, shownChanges);
    }

    [Fact]
    public async Task ADismissalDuringTheLoad_KeepsTheScreenHidden_AndSavesNothing()
    {
        var store = new FakeOnboardingDismissalStore { ReadGate = new TaskCompletionSource() };
        var vm = Start(store, out _, out var navigation);
        var load = vm.OnMainWindowShownAsync(true);

        navigation.GoToSettings();
        navigation.GoToDashboard();
        vm.DismissAndRemember(); // the screen is not showing yet: nothing to remember
        store.ReadGate.SetResult();
        await load;

        Assert.False(vm.IsVisible);
        Assert.Equal(0, store.Writes);
    }

    // ---- Kit ------------------------------------------------------------------------------------------------------

    private string FilePath => Path.Combine(_directory, "onboarding-settings.json");

    private JsonOnboardingDismissalStore JsonStore() =>
        new(new OnboardingSettingsStorageOptions { FilePath = FilePath }, NullLogger<JsonOnboardingDismissalStore>.Instance);

    private static async Task AssertNextStartShows(IOnboardingDismissalStore store)
    {
        var next = Start(store, out _);
        await next.OnMainWindowShownAsync(true);
        Assert.True(next.IsVisible);
    }

    private static OnboardingViewModel Start(IOnboardingDismissalStore store, out EditorCounts editor,
        ServerLoadStatus status = ServerLoadStatus.NotFound, ILogger<OnboardingViewModel>? logger = null) =>
        Start(store, out editor, out _, status, logger);

    private static OnboardingViewModel Start(IOnboardingDismissalStore store, out EditorCounts editor,
        out FakeNavigationService navigation, ServerLoadStatus status = ServerLoadStatus.NotFound,
        ILogger<OnboardingViewModel>? logger = null)
    {
        var counts = new EditorCounts();
        editor = counts;
        navigation = new FakeNavigationService { CurrentDestination = NavigationDestination.Overview };
        var servers = new FakeServerService { LoadStatus = status };
        var actions = new OnboardingActions(
            new AsyncRelayCommand(() => { counts.Adds++; return Task.CompletedTask; }),
            new AsyncRelayCommand(() => { counts.Imports++; return Task.CompletedTask; }));
        return new OnboardingViewModel(servers, navigation, actions, new ActivationLatch(), store,
            logger ?? NullLogger<OnboardingViewModel>.Instance);
    }

    private sealed class EditorCounts
    {
        public int Adds;
        public int Imports;
    }

    private sealed class RecordingLogger : ILogger<OnboardingViewModel>
    {
        public List<string> Messages { get; } = [];
        public bool IsEnabled(LogLevel level) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}
