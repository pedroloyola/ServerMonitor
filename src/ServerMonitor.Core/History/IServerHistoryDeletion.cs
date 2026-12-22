namespace ServerMonitor.Core.History;

/// <summary>
/// Deletes the history of one server (SVA-18). Kept apart from <see cref="IServerHistoryStore"/> so that adding it
/// changes no member of that interface and no implementation of it has to change. Only the single history writer
/// calls it, after the user confirmed a removal and the server was really removed (ADR-015 §11).
/// </summary>
public interface IServerHistoryDeletion
{
    /// <summary>Deletes every history row of <paramref name="serverId"/> and touches no other server's rows.
    /// Returns <c>true</c> only when the delete completed (also when there was nothing to delete); <c>false</c>
    /// when the store is unavailable or the delete failed. Never throws for a database failure.</summary>
    Task<bool> DeleteServerAsync(Guid serverId, CancellationToken cancellationToken = default);
}
