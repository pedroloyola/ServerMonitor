using ServerMonitor.Core.Enums;

namespace ServerMonitor.Core.Probes;

/// <summary>
/// One registered remote action: a constant script and an optional constant payload, run on a server only when the user
/// asks, through the same authenticated session and host trust as monitoring (ADR-035). The source build registers none.
/// <para>
/// Like an <see cref="IRemoteProbe"/>, an action is compiled and registered in the composition, and every property is
/// read ONCE, at start, and kept. An action whose values break the rules of <see cref="RemoteActionRegistry"/> is left
/// out. There is no way to register one later.
/// </para>
/// <para>
/// It runs as ONE exec of <c>sh -c '&lt;script&gt;'</c>, and standard input carries ONLY the payload (or nothing), then
/// end of file. No shell ever reads its script from standard input, so a command in the script can read the payload with
/// <c>cat</c> and gets exactly its bytes.
/// </para>
/// </summary>
public interface IRemoteAction
{
    /// <summary>Stable id, with the same rules as <see cref="IRemoteProbe.Id"/>.</summary>
    string Id { get; }

    /// <summary>The one operating system it runs on: <see cref="ServerOperatingSystem.Linux"/> or <see cref="ServerOperatingSystem.MacOS"/>.</summary>
    ServerOperatingSystem OperatingSystem { get; }

    /// <summary>
    /// The constant POSIX sh script, on ONE line (commands joined with <c>;</c> or <c>&amp;&amp;</c>), of at most
    /// <see cref="RemoteProbeLimits.MaxCommandLength"/> characters, with no control character, no single quote, no
    /// backslash and no exclamation mark, so it stays one literal single-quoted word for every login shell.
    /// </summary>
    string Command { get; }

    /// <summary>The constant bytes sent on standard input, at most <see cref="RemoteActionLimits.MaxPayloadBytes"/>. Empty for none.</summary>
    ReadOnlyMemory<byte> Payload { get; }

    /// <summary>The most standard output kept, in bytes, at most <see cref="RemoteActionLimits.MaxOutputLimitBytes"/>.</summary>
    int OutputLimitBytes { get; }

    /// <summary>How long the script may run, at most <see cref="RemoteActionLimits.MaxTimeout"/>.</summary>
    TimeSpan Timeout { get; }
}

/// <summary>Runs a registered <see cref="IRemoteAction"/> once, for one user gesture.</summary>
public interface IRemoteActionRunner
{
    /// <summary>
    /// Runs the action <paramref name="actionId"/> on server <paramref name="serverId"/>, spending
    /// <paramref name="gesture"/>. Every check is made before any SSH work, and a failed check is a
    /// <see cref="RemoteActionOutcomeKind.Refused"/> outcome. At most one action runs per server at a time. Throws
    /// <see cref="OperationCanceledException"/> only when <paramref name="cancellationToken"/> is cancelled.
    /// </summary>
    Task<RemoteActionOutcome> RunAsync(
        string actionId,
        Guid serverId,
        RemoteActionGesture? gesture,
        CancellationToken cancellationToken);
}

/// <summary>Fixed limits on remote actions.</summary>
public static class RemoteActionLimits
{
    /// <summary>The largest payload, in bytes (4 MiB).</summary>
    public const int MaxPayloadBytes = 4 * 1024 * 1024;

    /// <summary>The largest output limit one action may declare, in bytes (64 KiB).</summary>
    public const int MaxOutputLimitBytes = 64 * 1024;

    /// <summary>The longest timeout one action may declare.</summary>
    public static readonly TimeSpan MaxTimeout = TimeSpan.FromSeconds(120);
}
