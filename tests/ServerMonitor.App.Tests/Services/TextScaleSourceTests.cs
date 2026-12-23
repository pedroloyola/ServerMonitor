using System.Runtime.CompilerServices;
using ServerMonitor.App.Services;
using ServerMonitor.App.Views;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// SVA-21 PR A. The one shared text scale: normalized (NaN, an infinity or below 1 is 1), applied only through the
/// UI-thread post, each live listener told once per real change, held weakly (a dropped page leaks nothing), and the
/// Settings breakpoints it moves (the content width divided by the scale against 700).
/// </summary>
public sealed class TextScaleSourceTests
{
    private sealed class Listener : ITextScaleListener
    {
        public List<double> Told { get; } = [];

        public Action? OnTold { get; set; }

        public void OnTextScaleChanged(double scale)
        {
            Told.Add(scale);
            OnTold?.Invoke();
        }
    }

    // The UI dispatcher in a test: posted work waits until Run, so nothing is applied on the caller's thread.
    private sealed class Queue
    {
        private readonly List<Action> _pending = [];

        public void Post(Action action) => _pending.Add(action);

        public int Pending => _pending.Count;

        public void Run()
        {
            var work = _pending.ToArray();
            _pending.Clear();
            foreach (var action in work) action();
        }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1.5, 1.5)]
    [InlineData(2.25, 2.25)]
    [InlineData(0.99, 1)]
    [InlineData(0, 1)]
    [InlineData(-2, 1)]
    [InlineData(double.NaN, 1)]
    [InlineData(double.PositiveInfinity, 1)]
    [InlineData(double.NegativeInfinity, 1)]
    public void Normalize_CountsNaNInfinityAndBelowOneAsOne(double raw, double expected) =>
        Assert.Equal(expected, TextScaleSource.Normalize(raw));

    [Theory]
    [InlineData(1400, 2, 700)]
    [InlineData(1399, 2, 699.5)]
    [InlineData(700, 1, 700)]
    [InlineData(700, double.NaN, 700)]
    [InlineData(700, 0.5, 700)]
    [InlineData(1050, 1.5, 700)]
    public void EffectiveWidth_IsTheWidthDividedByTheNormalizedScale(double width, double scale, double expected) =>
        Assert.Equal(expected, TextScaleSource.EffectiveWidth(width, scale));

    [Fact]
    public void TheInitialValue_IsNormalized()
    {
        Assert.Equal(1, new TextScaleSource(double.NaN, _ => { }).Scale);
        Assert.Equal(1, new TextScaleSource(0.5, _ => { }).Scale);
        Assert.Equal(1.75, new TextScaleSource(1.75, _ => { }).Scale);
    }

    [Fact]
    public void ASystemChange_IsAppliedOnlyThroughThePost()
    {
        var queue = new Queue();
        var source = new TextScaleSource(1, queue.Post);
        var listener = new Listener();
        source.Subscribe(listener);

        source.OnSystemChanged(2);

        // Nothing on the raising thread: the scale and the listener wait for the UI thread.
        Assert.Equal(1, source.Scale);
        Assert.Empty(listener.Told);
        Assert.Equal(1, queue.Pending);

        queue.Run();
        Assert.Equal(2, source.Scale);
        Assert.Equal([2d], listener.Told);
    }

    [Fact]
    public void AnUnchangedValue_TellsNobody_AndANormalizedOneCountsAsUnchanged()
    {
        var queue = new Queue();
        var source = new TextScaleSource(1, queue.Post);
        var listener = new Listener();
        source.Subscribe(listener);

        source.OnSystemChanged(1);
        source.OnSystemChanged(double.NaN);
        source.OnSystemChanged(0.8);
        queue.Run();

        Assert.Empty(listener.Told);
        Assert.Equal(1, source.Scale);
    }

    [Fact]
    public void EveryLiveListener_IsToldOncePerChange_WithTheNormalizedScale()
    {
        var queue = new Queue();
        var source = new TextScaleSource(1.5, queue.Post);
        var first = new Listener();
        var second = new Listener();
        source.Subscribe(first);
        source.Subscribe(second);

        source.OnSystemChanged(2);
        source.OnSystemChanged(double.NaN);
        queue.Run();

        Assert.Equal([2d, 1d], first.Told);
        Assert.Equal([2d, 1d], second.Told);
    }

    /// <summary>
    /// SVA-21 PR A: the Settings triggers subscribe while the page is built, the page itself when it loads; each is told
    /// in that order and already reads the new scale, so the page's own re-placing comes after the state moved.
    /// </summary>
    [Fact]
    public void Listeners_AreToldInSubscriptionOrder_WithTheNewScaleAlreadyShared()
    {
        var queue = new Queue();
        var source = new TextScaleSource(1, queue.Post);
        var seen = new List<(string Who, double Shared)>();
        var trigger = new Listener();
        var page = new Listener();
        trigger.OnTold = () => seen.Add(("trigger", source.Scale));
        page.OnTold = () => seen.Add(("page", source.Scale));
        source.Subscribe(trigger);
        source.Subscribe(page);

        source.OnSystemChanged(2);
        queue.Run();

        Assert.Equal([("trigger", 2d), ("page", 2d)], seen);
    }

    [Fact]
    public void SubscribingTwice_TellsOnce()
    {
        var queue = new Queue();
        var source = new TextScaleSource(1, queue.Post);
        var listener = new Listener();
        source.Subscribe(listener);
        source.Subscribe(listener);

        Assert.Equal(1, source.LiveListeners);
        source.OnSystemChanged(2);
        queue.Run();
        Assert.Equal([2d], listener.Told);
    }

    [Fact]
    public void AnUnsubscribedListener_IsNotTold_AndTheOthersStill()
    {
        var queue = new Queue();
        var source = new TextScaleSource(1, queue.Post);
        var gone = new Listener();
        var kept = new Listener();
        source.Subscribe(gone);
        source.Subscribe(kept);
        source.Unsubscribe(gone);
        source.Unsubscribe(new Listener()); // not there: nothing

        source.OnSystemChanged(2);
        queue.Run();

        Assert.Empty(gone.Told);
        Assert.Equal([2d], kept.Told);
        Assert.Equal(1, source.LiveListeners);
    }

    [Fact]
    public void AListenerMayUnsubscribeWhileBeingTold()
    {
        var queue = new Queue();
        var source = new TextScaleSource(1, queue.Post);
        var first = new Listener();
        var second = new Listener();
        first.OnTold = () => source.Unsubscribe(first);
        source.Subscribe(first);
        source.Subscribe(second);

        source.OnSystemChanged(2);
        queue.Run();
        source.OnSystemChanged(3);
        queue.Run();

        Assert.Equal([2d], first.Told);
        Assert.Equal([2d, 3d], second.Told);
    }

    [Fact]
    public void ADroppedListener_IsCollected_AndPruned_WithoutUnsubscribing()
    {
        var queue = new Queue();
        var source = new TextScaleSource(1, queue.Post);
        var kept = new Listener();
        source.Subscribe(kept);
        // Pages recreated many times: each one subscribes and is dropped without unsubscribing.
        var dropped = SubscribeDropped(source, 50);

        Collect();

        Assert.All(dropped, reference => Assert.False(reference.TryGetTarget(out _)));
        Assert.Equal(1, source.LiveListeners);
        source.OnSystemChanged(2);
        queue.Run();
        Assert.Equal([2d], kept.Told);
        GC.KeepAlive(kept);
    }

    [Fact]
    public void TheSourceHoldsNoStrongReference_SoAnUnsubscribedTreeIsNeverKeptAlive()
    {
        var source = new TextScaleSource(1, _ => { });
        var dropped = SubscribeDropped(source, 1);

        Collect();

        Assert.False(dropped[0].TryGetTarget(out _));
        Assert.Equal(0, source.LiveListeners);
    }

    [Fact]
    public void ANullListenerOrPost_IsRefused()
    {
        Assert.Throws<ArgumentNullException>(() => new TextScaleSource(1, null!));
        var source = new TextScaleSource(1, _ => { });
        Assert.Throws<ArgumentNullException>(() => source.Subscribe(null!));
        Assert.Throws<ArgumentNullException>(() => source.Unsubscribe(null!));
    }

    // FIX-OVERVIEW-FIT D-3 + SVA-21: the link cards stack where the Settings rows stack, at the scaled 700.
    [Theory]
    [InlineData(1280, 1, 2)]
    [InlineData(700, 1, 2)]
    [InlineData(699, 1, 1)]
    [InlineData(1400, 2, 2)]
    [InlineData(1399, 2, 1)]
    [InlineData(1280, 2, 1)]
    [InlineData(1050, 1.5, 2)]
    [InlineData(1049, 1.5, 1)]
    [InlineData(1280, double.NaN, 2)]
    [InlineData(1280, 0.5, 2)]
    public void TheLinkCards_StackBelowTheScaledBreakpoint(double viewport, double scale, int expected) =>
        Assert.Equal(expected, SettingsLinkCardLayout.Columns(0, viewport, 100, scale));

    [Fact]
    public void TheLinkCards_KeepTheTextRoomInRealPixels()
    {
        // At 200 % and 1600 wide the breakpoint passes; a scaled text that does not fit its real column still stacks.
        var room = SettingsLinkCardLayout.TextRoom(2, 1600);
        Assert.Equal(2, SettingsLinkCardLayout.Columns(0, 1600, room, 2));
        Assert.Equal(1, SettingsLinkCardLayout.Columns(0, 1600, room + 1, 2));
        // Without a scale it is the rule it always was.
        Assert.Equal(SettingsLinkCardLayout.Columns(1, 900, 120), SettingsLinkCardLayout.Columns(1, 900, 120, 1));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Listener>[] SubscribeDropped(TextScaleSource source, int count)
    {
        var references = new WeakReference<Listener>[count];
        for (var i = 0; i < count; i++)
        {
            var listener = new Listener();
            source.Subscribe(listener);
            references[i] = new WeakReference<Listener>(listener);
        }

        return references;
    }

    private static void Collect()
    {
        for (var i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }
}
