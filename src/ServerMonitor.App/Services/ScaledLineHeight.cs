using System.Runtime.CompilerServices;

namespace ServerMonitor.App.Services;

/// <summary>
/// SVA-21 PR B. The rule of the shared typography: a style's line height token grows with the Windows text scale, so a
/// fixed BlockLineHeight no longer squeezes text that Windows made larger. At a scale of 1 the result is the token
/// itself (token x 1 is exact in IEEE arithmetic), so nothing changes at 100 %. Pure: no XAML type.
/// </summary>
public static class ScaledLineHeight
{
    /// <summary>A usable token: finite and above 0. Anything else means "no line height from the ramp".</summary>
    public static bool IsToken(double token) => double.IsFinite(token) && token > 0;

    /// <summary>
    /// The line height for a token at a scale. <paramref name="scalesWithText"/> is false for a text that does not take the
    /// system text scale (IsTextScaleFactorEnabled off) or that sits in a fixed slot of another screen (SVA-73): it keeps
    /// the token, as before PR B.
    /// </summary>
    public static double For(double token, double scale, bool scalesWithText) =>
        scalesWithText ? token * TextScaleSource.Normalize(scale) : token;
}

/// <summary>
/// SVA-21 PR B. The texts whose line height follows the scale, held weakly: a text that is dropped is collected without
/// leaving anything behind, and there is no subscription per text (one listener walks this set on a change). UI thread.
/// Each text is held by a short weak reference, cleared before finalizers run, so a finalized text is never walked.
/// The set is not keyed by the text: a WinRT text on screen can lose its managed wrapper while nothing managed holds
/// it, and a table keyed by that wrapper then loses the text for good. A weak reference to a WinRT object also keeps a
/// native weak reference, so it still reaches a text whose wrapper was collected, through a new wrapper, for as long as
/// the native text lives. The same text can then be listed twice (its old and its new wrapper both tracked): the walk
/// keeps one. Dead entries are dropped on the walk and, so the set does not grow between two changes, whenever it
/// doubles.
/// </summary>
public sealed class TextScaleTargets<T>
    where T : class
{
    private const int FirstPrune = 64;

    // Each target to its entry, so tracking it again is one lookup and forgetting it finds its entry.
    private readonly ConditionalWeakTable<T, WeakReference<T>> _entries = new();
    private readonly HashSet<WeakReference<T>> _targets = [];
    private int _pruneAt = FirstPrune;

    public void Track(T target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (_entries.TryGetValue(target, out _)) return;
        var entry = new WeakReference<T>(target);
        _entries.Add(target, entry);
        _targets.Add(entry);
        if (_targets.Count < _pruneAt) return;
        _targets.RemoveWhere(static reference => !reference.TryGetTarget(out _));
        _pruneAt = Math.Max(FirstPrune, _targets.Count * 2);
    }

    public void Forget(T target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!_entries.TryGetValue(target, out var entry)) return;
        _entries.Remove(target);
        _targets.Remove(entry);
    }

    /// <summary>The live targets now, each once, as a copy (applying to one never changes the set being walked).</summary>
    public IReadOnlyList<T> Snapshot()
    {
        var live = new List<T>(_targets.Count);
        var seen = new HashSet<T>(ReferenceEqualityComparer.Instance);
        _targets.RemoveWhere(reference =>
        {
            if (!reference.TryGetTarget(out var target) || !seen.Add(target)) return true;
            live.Add(target);
            _entries.AddOrUpdate(target, reference); // A new wrapper is known from now on: tracking it again is a no-op.
            return false;
        });

        return live;
    }

    /// <summary>Entries held now, dead ones included until the next walk or prune. For the leak tests.</summary>
    internal int Count => _targets.Count;
}
