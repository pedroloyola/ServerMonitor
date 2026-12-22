using System.Collections.Concurrent;
using ServerMonitor.Core.Monitoring;

namespace ServerMonitor.App.Services;

public sealed class ServerMonitoringStateStore : IServerMonitoringStateStore
{
    private readonly ConcurrentDictionary<Guid, ServerMonitoringState> _states = new();

    // SVA-17: writes take this lock so a generation check and the write it guards are one step (no check-then-set
    // window for Remove to fall into). Reads stay lock-free; StateChanged is raised after the lock is released.
    private readonly object _writes = new();
    private readonly Dictionary<Guid, long> _generations = [];
    private long _lastGeneration;

    public event EventHandler<Guid>? StateChanged;

    /// <summary>Test seam: how many servers hold a write generation (bounded by the configured servers).</summary>
    internal int GenerationCountForTests
    {
        get { lock (_writes) { return _generations.Count; } }
    }

    public ServerMonitoringState Get(Guid serverId) =>
        _states.TryGetValue(serverId, out var state) ? state : ServerMonitoringState.Initial(serverId);

    public bool TryGet(Guid serverId, out ServerMonitoringState state) =>
        _states.TryGetValue(serverId, out state!);

    public IReadOnlyCollection<ServerMonitoringState> GetAll() => _states.Values.ToArray();

    public void Set(ServerMonitoringState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_writes)
        {
            _states[state.ServerId] = state;
        }

        StateChanged?.Invoke(this, state.ServerId);
    }

    public void Remove(Guid serverId)
    {
        bool removed;
        lock (_writes)
        {
            _generations.Remove(serverId);
            removed = _states.TryRemove(serverId, out _);
        }

        if (removed)
        {
            StateChanged?.Invoke(this, serverId);
        }
    }

    public void RetainOnly(IReadOnlySet<Guid> serverIds)
    {
        ArgumentNullException.ThrowIfNull(serverIds);
        List<Guid> removed = [];
        lock (_writes)
        {
            foreach (var id in _generations.Keys.Where(id => !serverIds.Contains(id)).ToArray())
            {
                _generations.Remove(id);
            }

            foreach (var id in _states.Keys.Where(id => !serverIds.Contains(id)).ToArray())
            {
                if (_states.TryRemove(id, out _))
                {
                    removed.Add(id);
                }
            }
        }

        foreach (var id in removed)
        {
            StateChanged?.Invoke(this, id);
        }
    }

    public long Claim(ServerMonitoringState initial)
    {
        ArgumentNullException.ThrowIfNull(initial);
        long generation;
        lock (_writes)
        {
            generation = ++_lastGeneration;
            _generations[initial.ServerId] = generation;
            _states[initial.ServerId] = initial;
        }

        StateChanged?.Invoke(this, initial.ServerId);
        return generation;
    }

    public long Acquire(Guid serverId)
    {
        lock (_writes)
        {
            if (!_generations.TryGetValue(serverId, out var generation))
            {
                generation = ++_lastGeneration;
                _generations[serverId] = generation;
            }

            return generation;
        }
    }

    public bool TryUpdate(
        Guid serverId,
        long generation,
        Func<ServerMonitoringState, ServerMonitoringState> update,
        out ServerMonitoringState previous,
        out ServerMonitoringState next)
    {
        ArgumentNullException.ThrowIfNull(update);
        lock (_writes)
        {
            previous = Get(serverId);
            if (!_generations.TryGetValue(serverId, out var current) || current != generation)
            {
                next = previous;
                return false;
            }

            next = update(previous);
            if (ReferenceEquals(next, previous))
            {
                return true; // the update kept the state as it was: nothing to write or announce
            }

            _states[serverId] = next;
        }

        StateChanged?.Invoke(this, serverId);
        return true;
    }
}
