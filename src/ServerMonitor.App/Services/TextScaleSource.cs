namespace ServerMonitor.App.Services;

/// <summary>Told when the shared text scale changes, on the UI thread. Held weakly by <see cref="TextScaleSource"/>.</summary>
public interface ITextScaleListener
{
    void OnTextScaleChanged(double scale);
}

/// <summary>
/// SVA-21. The one text-scale value the whole app reads, fed by one system subscription (<see cref="SystemTextScale"/>).
/// Listeners are held by weak reference, so a page or a trigger that is dropped is collected without unsubscribing,
/// and a dead one is pruned on the next change. The system raises its change off the UI thread: the change is handed to
/// the <c>post</c> callback (the UI dispatcher in the app) and only applied there, so <see cref="Scale"/> and every
/// listener call happen on the UI thread. Pure: no XAML type, unit-tested without a window.
/// </summary>
public sealed class TextScaleSource
{
    private readonly Action<Action> _post;
    private readonly List<WeakReference<ITextScaleListener>> _listeners = [];

    /// <param name="initial">The system value read on the UI thread when the source is created.</param>
    /// <param name="post">Runs an action on the UI thread later (DispatcherQueue.TryEnqueue in the app).</param>
    public TextScaleSource(double initial, Action<Action> post)
    {
        ArgumentNullException.ThrowIfNull(post);
        _post = post;
        Scale = Normalize(initial);
    }

    /// <summary>The current scale, at least 1. Read it on the UI thread.</summary>
    public double Scale { get; private set; }

    /// <summary>NaN, an infinity or a value below 1 counts as 1 (no smaller text than the design).</summary>
    public static double Normalize(double raw) => double.IsFinite(raw) && raw >= 1 ? raw : 1;

    /// <summary>The width the breakpoints compare: the real width divided by the scale (the real width when not finite).</summary>
    public static double EffectiveWidth(double width, double scale) => width / Normalize(scale);

    /// <summary>Adds a listener once (a second call with the same one is ignored). UI thread.</summary>
    public void Subscribe(ITextScaleListener listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        Prune();
        if (_listeners.Any(reference => reference.TryGetTarget(out var target) && ReferenceEquals(target, listener))) return;
        _listeners.Add(new WeakReference<ITextScaleListener>(listener));
    }

    /// <summary>Removes a listener (nothing when it is not there). UI thread.</summary>
    public void Unsubscribe(ITextScaleListener listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        _listeners.RemoveAll(reference => !reference.TryGetTarget(out var target) || ReferenceEquals(target, listener));
    }

    /// <summary>The system's change, from any thread: applied on the UI thread through <c>post</c>, never here.</summary>
    public void OnSystemChanged(double raw) => _post(() => Apply(raw));

    /// <summary>Listeners still alive (pruning the dead ones). For the tests and the leak check.</summary>
    internal int LiveListeners
    {
        get
        {
            Prune();
            return _listeners.Count;
        }
    }

    // UI thread. Each live listener is told once per real change, over a copy (a listener may unsubscribe while told).
    private void Apply(double raw)
    {
        var scale = Normalize(raw);
        if (scale == Scale) return;
        Scale = scale;
        foreach (var reference in _listeners.ToArray())
        {
            if (reference.TryGetTarget(out var listener)) listener.OnTextScaleChanged(scale);
        }

        Prune();
    }

    private void Prune() => _listeners.RemoveAll(reference => !reference.TryGetTarget(out _));
}
