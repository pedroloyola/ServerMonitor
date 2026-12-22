using ServerMonitor.Core.Monitoring;

namespace ServerMonitor.App.Services;

/// <summary>
/// Transient, in-memory store of per-server <see cref="ServerMonitoringState"/>. The
/// monitoring engine writes it; the UI observes <see cref="StateChanged"/> to render
/// health, staleness and the refresh indicator. Never persisted; holds no metric values.
/// </summary>
public interface IServerMonitoringStateStore
{
    event EventHandler<Guid>? StateChanged;

    ServerMonitoringState Get(Guid serverId);

    /// <summary>
    /// Reads only an explicitly stored state. Unlike <see cref="Get"/>, removal events do
    /// not become synthetic Unknown observations for transition consumers.
    /// </summary>
    bool TryGet(Guid serverId, out ServerMonitoringState state);

    IReadOnlyCollection<ServerMonitoringState> GetAll();

    void Set(ServerMonitoringState state);

    /// <summary>Removes the server's state and retires its write generation (see <see cref="Claim"/>).</summary>
    void Remove(Guid serverId);

    /// <summary>Removes the state and retires the generation of every server not in <paramref name="serverIds"/>.</summary>
    void RetainOnly(IReadOnlySet<Guid> serverIds);

    /// <summary>
    /// Stores <paramref name="initial"/> and returns a new write generation for its server. Only writes made with the
    /// server's current generation are applied (<see cref="TryUpdate"/>); <see cref="Remove"/> or a later claim retires it.
    /// </summary>
    long Claim(ServerMonitoringState initial);

    /// <summary>The server's current write generation, or a new one when it has none. Stores nothing.</summary>
    long Acquire(Guid serverId);

    /// <summary>
    /// Applies <paramref name="update"/> to the server's state (or its initial state) atomically, only while
    /// <paramref name="generation"/> is still its current one. False, and nothing written, when it was retired. An update
    /// that returns the state it was given writes and announces nothing.
    /// </summary>
    bool TryUpdate(
        Guid serverId,
        long generation,
        Func<ServerMonitoringState, ServerMonitoringState> update,
        out ServerMonitoringState previous,
        out ServerMonitoringState next);
}
