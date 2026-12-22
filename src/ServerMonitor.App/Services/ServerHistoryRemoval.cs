using Microsoft.Extensions.Logging;

namespace ServerMonitor.App.Services;

/// <summary>
/// SVA-18: removing a server also deletes its built-in metrics history (ADR-015 §11, SVA-18 amendment). Called by
/// the one removal path only after the user confirmed AND the server was really removed. It never deletes history for
/// any other reason: hide, edit, OS change and backup restore do not call it, and a server missing from the list is
/// never taken to mean "removed".
/// </summary>
public interface IServerHistoryRemoval
{
    /// <summary>Queues the deletion and returns at once. Never throws and never waits for the database, so a failed
    /// or unavailable history store can neither fail the removal nor block the UI.</summary>
    void ServerRemoved(Guid serverId);
}

/// <summary>The default for a composition without the History module: there is no history to delete.</summary>
public sealed class NullServerHistoryRemoval : IServerHistoryRemoval
{
    public void ServerRemoved(Guid serverId)
    {
    }
}

public sealed class ServerHistoryRemoval : IServerHistoryRemoval
{
    private readonly Func<Guid, Task<bool>> _delete;
    private readonly Action<Guid> _forgetCadence;
    private readonly ILogger<ServerHistoryRemoval> _logger;

    public ServerHistoryRemoval(HistoryWriterService writer, HistoryRecorder recorder, ILogger<ServerHistoryRemoval> logger)
        : this(
            serverId => writer.DeleteServerAsync(serverId),
            serverId => recorder.Forget(serverId),
            logger)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(recorder);
    }

    /// <summary>TEST SEAM: the same behaviour over a scripted delete.</summary>
    internal ServerHistoryRemoval(Func<Guid, Task<bool>> delete, Action<Guid> forgetCadence, ILogger<ServerHistoryRemoval> logger)
    {
        _delete = delete ?? throw new ArgumentNullException(nameof(delete));
        _forgetCadence = forgetCadence ?? throw new ArgumentNullException(nameof(forgetCadence));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public void ServerRemoved(Guid serverId)
    {
        Task<bool> request;
        try
        {
            // Runs synchronously up to the enqueue, so the request is in the writer's queue before this returns
            // (unless the queue is full): an exit right after the removal still drains it at StopAsync.
            request = _delete(serverId);
        }
        catch (Exception exception)
        {
            _logger.LogWarning("History delete of a removed server was not queued. Type: {Type}.", exception.GetType().Name);
            return;
        }

        _ = ObserveAsync(request, serverId);
    }

    private async Task ObserveAsync(Task<bool> request, Guid serverId)
    {
        try
        {
            if (!await request.ConfigureAwait(false))
            {
                _logger.LogInformation(
                    "History of a removed server not deleted yet; retried later, else removed by retention.");
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning("History delete of a removed server ended with {Type}.", exception.GetType().Name);
        }
        finally
        {
            // Only memory: the recorder's cadence marker of a server that no longer exists.
            try
            {
                _forgetCadence(serverId);
            }
            catch (Exception)
            {
                // Never surfaces; the marker is a few bytes.
            }
        }
    }
}
