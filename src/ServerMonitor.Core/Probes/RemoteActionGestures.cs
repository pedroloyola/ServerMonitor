namespace ServerMonitor.Core.Probes;

/// <summary>
/// A single-use proof that the user asked for one action on one server, issued by <see cref="RemoteActionGestures"/>.
/// It carries no secret worth stealing: it is only good for the issuer that made it, once, within
/// <see cref="RemoteActionGestures.Lifetime"/>.
/// </summary>
public sealed class RemoteActionGesture
{
    private int _spent;

    internal RemoteActionGesture(RemoteActionGestures issuer, Guid serverId, string actionId, DateTimeOffset issuedAt)
    {
        Issuer = issuer;
        ServerId = serverId;
        ActionId = actionId;
        IssuedAt = issuedAt;
    }

    internal RemoteActionGestures Issuer { get; }

    internal Guid ServerId { get; }

    internal string ActionId { get; }

    internal DateTimeOffset IssuedAt { get; }

    /// <summary>True for the first caller only.</summary>
    internal bool TrySpend() => Interlocked.Exchange(ref _spent, 1) == 0;
}

/// <summary>
/// Issues and checks <see cref="RemoteActionGesture"/>s. Only the command handler of a button the user pressed is given
/// this (through the composition); the poll loop, the monitoring engine and the probe scheduler are not. Issuing from
/// background work (<see cref="RemoteActionContext.IsBackground"/>) throws, so a bug there fails loudly instead of
/// running an action.
/// </summary>
public sealed class RemoteActionGestures
{
    /// <summary>How long a gesture stays good after it was issued.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _timeProvider;

    public RemoteActionGestures()
        : this(null)
    {
    }

    public RemoteActionGestures(TimeProvider? timeProvider)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Issues a gesture for <paramref name="actionId"/> on <paramref name="serverId"/>. Call it only from the handler of a user's click.</summary>
    public RemoteActionGesture Issue(Guid serverId, string actionId)
    {
        ArgumentNullException.ThrowIfNull(actionId);
        if (RemoteActionContext.IsBackground)
        {
            throw new InvalidOperationException("A remote action gesture cannot be issued from background work.");
        }

        return new RemoteActionGesture(this, serverId, actionId, _timeProvider.GetUtcNow());
    }

    /// <summary>
    /// Spends <paramref name="gesture"/> when it was issued here, for this server and action, is not older than
    /// <see cref="Lifetime"/> and was never spent. A gesture offered for the wrong server or action is spent all the same.
    /// </summary>
    public bool TrySpend(RemoteActionGesture? gesture, Guid serverId, string actionId)
    {
        if (gesture is null || !ReferenceEquals(gesture.Issuer, this) || !gesture.TrySpend())
        {
            return false;
        }

        var age = _timeProvider.GetUtcNow() - gesture.IssuedAt;
        return age >= TimeSpan.Zero
               && age <= Lifetime
               && gesture.ServerId == serverId
               && string.Equals(gesture.ActionId, actionId, StringComparison.Ordinal);
    }
}

/// <summary>
/// Marks background work. The poll loop and each probe batch run inside <see cref="EnterBackground"/>; a remote action
/// asked for from there is refused even with a gesture, and no gesture can be issued there.
/// </summary>
public static class RemoteActionContext
{
    private static readonly AsyncLocal<int> Depth = new();

    /// <summary>True inside <see cref="EnterBackground"/>, on this async flow and the work it starts.</summary>
    public static bool IsBackground => Depth.Value > 0;

    /// <summary>Marks the current async flow as background work until the returned scope is disposed.</summary>
    public static IDisposable EnterBackground()
    {
        Depth.Value++;
        return new Scope();
    }

    private sealed class Scope : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Depth.Value--;
            }
        }
    }
}
