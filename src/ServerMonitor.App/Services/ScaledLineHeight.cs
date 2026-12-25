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
/// The table still lists a dropped text after its finalizer ran, until it is really collected; a WinRT text is disposed
/// by then. So each text maps to a short weak reference to itself, cleared before finalizers run, and only a text it
/// still reaches is walked.
/// </summary>
public sealed class TextScaleTargets<T>
    where T : class
{
    private readonly ConditionalWeakTable<T, WeakReference<T>> _targets = new();

    public void Track(T target)
    {
        ArgumentNullException.ThrowIfNull(target);
        _ = _targets.GetValue(target, static key => new WeakReference<T>(key));
    }

    public void Forget(T target)
    {
        ArgumentNullException.ThrowIfNull(target);
        _targets.Remove(target);
    }

    /// <summary>The live targets now, as a copy (applying to one never changes the set being walked).</summary>
    public IReadOnlyList<T> Snapshot()
    {
        var live = new List<T>();
        foreach (var pair in _targets)
        {
            if (pair.Value.TryGetTarget(out var target)) live.Add(target);
        }

        return live;
    }
}
