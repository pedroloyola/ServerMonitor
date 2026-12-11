using ServerMonitor.Core.Enums;

namespace ServerMonitor.Core.Probes;

/// <summary>How one remote action ended.</summary>
public enum RemoteActionOutcomeKind
{
    /// <summary>The script ran and exited. <see cref="RemoteActionOutcome.ExitStatus"/> may be non-zero.</summary>
    Completed,

    /// <summary>A check failed before any SSH work; <see cref="RemoteActionOutcome.Refusal"/> says which.</summary>
    Refused,

    /// <summary>The script wrote more than the action's limit. No output is delivered.</summary>
    OutputExceededLimit,

    /// <summary>The script did not finish within the action's timeout.</summary>
    TimedOut,

    /// <summary>
    /// The server could not be reached or its host key is not the trusted one (see
    /// <see cref="RemoteActionOutcome.ConnectionError"/>), the script could not be run, or its output was not UTF-8.
    /// </summary>
    Failed,
}

/// <summary>Why a remote action was refused before any SSH work.</summary>
public enum RemoteActionRefusal
{
    /// <summary>Called from background work (the poll loop or a probe batch), where no action may run.</summary>
    BackgroundContext,

    /// <summary>No gesture, or one that was already spent, expired, or issued for another server or action.</summary>
    NoGesture,

    /// <summary>No registered action has that id (or it was left out at start).</summary>
    UnknownAction,

    /// <summary>No such server, it is not monitored, or it has no credential.</summary>
    ServerUnavailable,

    /// <summary>The server's operating system is not the action's, or is not known yet.</summary>
    WrongOperatingSystem,

    /// <summary>Another action is already running on that server.</summary>
    Busy,
}

/// <summary>
/// One remote action. Output is present only for <see cref="RemoteActionOutcomeKind.Completed"/>, and stays on this
/// computer: it is never logged, and the caller reads what it needs from it and drops the rest. Standard error is never
/// returned.
/// </summary>
/// <param name="Kind">How it ended.</param>
/// <param name="Refusal">Why it was refused, for <see cref="RemoteActionOutcomeKind.Refused"/> only.</param>
/// <param name="ConnectionError">The connection's error code for a <see cref="RemoteActionOutcomeKind.Failed"/> session, otherwise null.</param>
/// <param name="ExitStatus">The exit status when the script exited, otherwise null.</param>
/// <param name="StandardOutput">Standard output, for a completed action only.</param>
public sealed record RemoteActionOutcome(
    RemoteActionOutcomeKind Kind,
    RemoteActionRefusal? Refusal,
    SshConnectionErrorCode? ConnectionError,
    int? ExitStatus,
    string? StandardOutput)
{
    /// <summary>A refusal, with no exit status and no output.</summary>
    public static RemoteActionOutcome Refused(RemoteActionRefusal refusal) =>
        new(RemoteActionOutcomeKind.Refused, refusal, null, null, null);

    /// <summary>Never prints the output, so an outcome that reaches a log by accident carries no server data.</summary>
    public override string ToString() =>
        $"RemoteActionOutcome {{ Kind = {Kind}, Refusal = {Refusal}, ConnectionError = {ConnectionError}, ExitStatus = {ExitStatus} }}";
}
