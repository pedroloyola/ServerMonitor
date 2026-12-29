using System.Collections.Concurrent;
using ServerMonitor.Core.Interfaces;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Monitoring;
using ServerMonitor.Core.Probes;

namespace ServerMonitor.App.Services;

/// <summary>
/// The last snapshot per server, one refresh at a time per server. SVA-71 PR 2: each successful snapshot is published
/// with the server's effective disk state (<see cref="EffectiveDiskTracker"/>), built here once per collection, so every
/// reader sees the same disks. The state is in memory, restarts when the server's host or port changes, and is dropped
/// with the server.
/// </summary>
public sealed class ServerMetricsStore(IServerMetricsCollector collector, TimeProvider? timeProvider = null) : IServerMetricsStore
{
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly ConcurrentDictionary<Guid, ServerMetricsSnapshot> _lastSnapshots = new();
    private readonly ConcurrentDictionary<Guid, Task<ServerMetricsCollectionResult>> _inFlight = new();
    private readonly ConcurrentDictionary<Guid, DiskState> _disks = new();

    public ServerMetricsSnapshot? GetLastSnapshot(Guid serverId) => _lastSnapshots.GetValueOrDefault(serverId);

    public Task<ServerMetricsCollectionResult> RefreshAsync(
        Server server,
        CancellationToken cancellationToken = default) =>
        RefreshAsync(server, null, cancellationToken);

    public Task<ServerMetricsCollectionResult> RefreshAsync(
        Server server,
        RemoteProbeReservation? probes,
        CancellationToken cancellationToken = default)
    {
        if (server is null)
        {
            // The reservation is ours from here on: close it, or the server's second phase would stay reserved forever.
            probes?.Complete();
            throw new ArgumentNullException(nameof(server));
        }

        // Single-flight per ServerId. The in-flight Task is registered (TryAdd)
        // before the collection starts running, so—unlike a GetOrAdd factory that
        // awaits—a synchronously-completing collector can never run its cleanup
        // ahead of insertion and strand a finished Task in the map. A stranded
        // Task would freeze every later refresh on the first result and never
        // re-collect. Different ServerIds use different keys and stay independent.
        while (true)
        {
            if (_inFlight.TryGetValue(server.Id, out var existing))
            {
                // Joining a refresh already under way: its session runs no probes of ours.
                probes?.Complete();
                return existing;
            }

            var completion = new TaskCompletionSource<ServerMetricsCollectionResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            if (_inFlight.TryAdd(server.Id, completion.Task))
            {
                _ = CollectAsync(server, probes, completion, cancellationToken);
                return completion.Task;
            }

            // Lost the race to another caller for the same server: our unused
            // completion is discarded and we return the winner's shared Task.
        }
    }

    public void Remove(Guid serverId)
    {
        _lastSnapshots.TryRemove(serverId, out _);
        _disks.TryRemove(serverId, out _);
    }

    private async Task CollectAsync(
        Server server,
        RemoteProbeReservation? probes,
        TaskCompletionSource<ServerMetricsCollectionResult> completion,
        CancellationToken cancellationToken)
    {
        try
        {
            // The built-in result is published from the collector's callback, so the refresh completes while the
            // probes still run; the result the collector returns afterwards is then the same one and is ignored.
            var phases = new MetricsCollectionPhases(result => Publish(server, completion, result), probes);
            var result = await collector.CollectAsync(server, phases, cancellationToken).ConfigureAwait(false);
            Publish(server, completion, result);
        }
        catch (OperationCanceledException exception)
        {
            Evict(server.Id, completion.Task);
            completion.TrySetCanceled(exception.CancellationToken);
        }
        catch (Exception exception)
        {
            Evict(server.Id, completion.Task);
            completion.TrySetException(exception);
        }
        finally
        {
            probes?.Complete();
        }
    }

    private void Publish(
        Server server,
        TaskCompletionSource<ServerMetricsCollectionResult> completion,
        ServerMetricsCollectionResult result)
    {
        var serverId = server.Id;
        if (completion.Task.IsCompleted)
        {
            return;
        }

        if (result.IsSuccess)
        {
            var update = DisksOf(server).Apply(result.Snapshot!, _clock.GetUtcNow());
            result = result with { Snapshot = update.Snapshot, RemovedDisks = update.Removed };
        }

        if (result.Snapshot is not null)
        {
            _lastSnapshots[serverId] = result.Snapshot;
        }

        // Evict our own entry (conditional remove) before completing the Task,
        // so any caller resuming from the awaited Task always observes a cleared
        // slot and a subsequent refresh deterministically starts a fresh run.
        Evict(serverId, completion.Task);
        completion.TrySetResult(result);
    }

    // Another host or port is another machine: its disks start clean, as after a restart.
    private EffectiveDiskTracker DisksOf(Server server)
    {
        var host = (server.Host ?? string.Empty).Trim().ToLowerInvariant();
        var state = _disks.AddOrUpdate(
            server.Id,
            _ => new DiskState(host, server.Port, new EffectiveDiskTracker()),
            (_, existing) => existing.Host == host && existing.Port == server.Port
                ? existing
                : new DiskState(host, server.Port, new EffectiveDiskTracker()));
        return state.Tracker;
    }

    private sealed record DiskState(string Host, int Port, EffectiveDiskTracker Tracker);

    private void Evict(Guid serverId, Task<ServerMetricsCollectionResult> completionTask) =>
        _inFlight.TryRemove(
            new KeyValuePair<Guid, Task<ServerMetricsCollectionResult>>(serverId, completionTask));
}
