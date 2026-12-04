namespace ServerMonitor.Features;

/// <summary>
/// Optional, for the view of a <see cref="ServerPage"/> whose heading is <see cref="ServerPageHeading.OwnedByPage"/>:
/// a view that implements it gives the shell its <see cref="ServerPageBackTarget"/>, so the page's own inner state (a
/// detail inside the page, say) can take over the shell's way back while it is shown. The shell reads
/// <see cref="BackTarget"/> once, when it places the view; a page whose heading the shell draws keeps the shell's way back
/// whatever the view implements. A view that does not implement it changes nothing.
/// <para>
/// The view of an unlisted page (<see cref="ShellContributions.UnlistedPages"/>) may implement it too: while its target
/// is set, the window's "‹ Definições" above the page shows "‹ <see cref="ServerPageBackTarget.Label"/>" and runs the
/// page's own action instead of returning to Settings. The window reads <see cref="BackTarget"/> each time the page is
/// shown, and the view is shown again on later visits, so the page clears its target whenever it shows its outer state.
/// </para>
/// </summary>
public interface IServerPageBackTargetOwner
{
    /// <summary>The view's back target, the same object for the life of the view. Never null.</summary>
    ServerPageBackTarget BackTarget { get; }
}

/// <summary>
/// The way back of a server page's inner state, owned by the page's view and shown by the shell
/// (<see cref="IServerPageBackTargetOwner"/>).
/// <para>
/// While a target is set, the shell's way back shows "‹ <see cref="Label"/>" and runs the page's own action (for example
/// "‹ List", from a detail back to the page's list) instead of returning to the server. When it is cleared, the shell
/// shows its usual "‹ server" again. The page still never navigates: the action only changes the page's own state, and
/// the page clears the target when it is back in its outer state.
/// </para>
/// <para>
/// Fail-safe: setting a blank label or no action clears the target, and an action that throws is cleared too, so the
/// shell falls back to its usual way back instead of offering a way back that goes nowhere.
/// </para>
/// <para>
/// When the page changes state, it calls <see cref="RequestHeadingFocus"/> so the shell moves the focus to the page's
/// current level 1 heading, as it does when the page opens. Every member is called on the UI thread, and the events are
/// raised on the thread that made the change.
/// </para>
/// </summary>
public sealed class ServerPageBackTarget
{
    private Action? _action;

    /// <summary>Raised when the target is set, cleared or its label changes. Not raised when nothing changes.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised by <see cref="RequestHeadingFocus"/>.</summary>
    public event EventHandler? HeadingFocusRequested;

    /// <summary>The label of the way back while a target is set, or null when the shell's usual way back applies.</summary>
    public string? Label { get; private set; }

    /// <summary>True while a target is set: <see cref="Label"/> is not blank and there is an action to run.</summary>
    public bool IsSet => Label is not null;

    /// <summary>
    /// Sets the way back: "‹ <paramref name="label"/>", running <paramref name="action"/> when invoked. A blank label
    /// or a null action clears the target instead.
    /// </summary>
    public void Set(string? label, Action? action)
    {
        if (string.IsNullOrWhiteSpace(label) || action is null)
        {
            Clear();
            return;
        }

        _action = action;
        if (string.Equals(Label, label, StringComparison.Ordinal))
        {
            return;
        }

        Label = label;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Clears the way back, so the shell shows its usual "‹ server" again. Does nothing when none is set.</summary>
    public void Clear()
    {
        _action = null;
        if (Label is null)
        {
            return;
        }

        Label = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Asks the shell to move the focus to the page's current level 1 heading.</summary>
    public void RequestHeadingFocus() => HeadingFocusRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Runs the action of the target that is set. Returns false when none is set, or when the action threw: then the
    /// target is cleared and <paramref name="failure"/> holds the exception, and the caller falls back to its usual way back.
    /// </summary>
    public bool TryInvoke(out Exception? failure)
    {
        failure = null;
        if (_action is not { } action)
        {
            return false;
        }

        try
        {
            action();
            return true;
        }
        catch (Exception exception)
        {
            failure = exception;
            Clear();
            return false;
        }
    }
}
