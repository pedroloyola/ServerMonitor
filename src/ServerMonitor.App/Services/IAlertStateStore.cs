namespace ServerMonitor.App.Services;

/// <summary>
/// SVA-16: the notified problems that survive a restart (<c>alert-state.json</c>). Device-local, like the window
/// placement: not part of a backup and not behind the restore write gate.
/// </summary>
public interface IAlertStateStore
{
    /// <summary>
    /// The records the app wrote. Never throws: a missing, unknown, corrupt, oversized or unreadable file reads as
    /// empty (at worst an ongoing problem alerts once more).
    /// </summary>
    IReadOnlyList<NotifiedProblem> Read();

    /// <summary>Replaces every record atomically; false (logged, type only) when it could not be written. Never throws for I/O.</summary>
    bool TryWrite(IReadOnlyCollection<NotifiedProblem> problems);
}
