using System.Diagnostics.CodeAnalysis;
using ServerMonitor.Core.Enums;

namespace ServerMonitor.Core.Probes;

/// <summary>
/// The registered <see cref="IRemoteAction"/>s, each read and validated ONCE when this is created. An action has a
/// well-formed id, one operating system (Linux or macOS), and:
/// <list type="bullet">
/// <item>its script is ONE line of at most <see cref="RemoteProbeLimits.MaxCommandLength"/> characters, with no control
/// or separator character, no single quote, no backslash and no exclamation mark, so <c>sh -c '&lt;script&gt;'</c> is
/// one literal word for every login shell: fish reads <c>\\</c> and <c>\'</c> inside single quotes, and csh and tcsh
/// refuse a newline inside them and then run the following lines themselves;</item>
/// <item>its payload is at most <see cref="RemoteActionLimits.MaxPayloadBytes"/>, and is copied, so it cannot change
/// later;</item>
/// <item>its output limit and timeout are within <see cref="RemoteActionLimits"/>;</item>
/// <item>its id is not used by another action.</item>
/// </list>
/// An action that fails is left out, and <see cref="Rejected"/> says why by position only, never with the script.
/// This is the only place actions come from: there is no way to add one after it was built.
/// </summary>
public sealed class RemoteActionRegistry
{
    private readonly Dictionary<string, RemoteActionRegistration> _registrations;

    public RemoteActionRegistry(IEnumerable<IRemoteAction> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);

        var accepted = new Dictionary<string, RemoteActionRegistration>(StringComparer.Ordinal);
        var rejected = new List<string>();
        var position = 0;
        foreach (var action in actions)
        {
            if (TryRegister(action, out var registration, out var reason)
                && !accepted.TryAdd(registration.Id, registration))
            {
                reason = "another action already has its id";
            }

            if (reason is not null)
            {
                rejected.Add($"action #{position}: {reason}");
            }

            position++;
        }

        _registrations = accepted;
        Rejected = rejected;
    }

    /// <summary>How many actions were accepted.</summary>
    public int Count => _registrations.Count;

    /// <summary>Why each left-out action was left out, by position (never its script). For a log line.</summary>
    public IReadOnlyList<string> Rejected { get; }

    /// <summary>The accepted action with id <paramref name="actionId"/>, compared ordinal.</summary>
    public bool TryGet(string? actionId, [NotNullWhen(true)] out RemoteActionRegistration? registration)
    {
        registration = null;
        return actionId is not null && _registrations.TryGetValue(actionId, out registration);
    }

    private static bool TryRegister(
        IRemoteAction? action,
        [NotNullWhen(true)] out RemoteActionRegistration? registration,
        out string? reason)
    {
        registration = null;
        if (action is null)
        {
            reason = "it is null";
            return false;
        }

        string? id;
        ServerOperatingSystem operatingSystem;
        string? command;
        byte[] payload;
        int limit;
        TimeSpan timeout;
        try
        {
            // Read once and kept: the action cannot change what runs after this point.
            id = action.Id;
            operatingSystem = action.OperatingSystem;
            command = action.Command;
            var source = action.Payload;
            if (source.Length > RemoteActionLimits.MaxPayloadBytes)
            {
                reason = "its payload is too large";
                return false;
            }

            payload = source.ToArray();
            limit = action.OutputLimitBytes;
            timeout = action.Timeout;
        }
        catch (Exception exception)
        {
            reason = $"reading it threw {exception.GetType().Name}";
            return false;
        }

        reason = Validate(id, operatingSystem, command, limit, timeout);
        if (reason is not null)
        {
            return false;
        }

        registration = new RemoteActionRegistration(id!, operatingSystem, command!, payload, limit, timeout);
        return true;
    }

    internal static string? Validate(
        string? id,
        ServerOperatingSystem operatingSystem,
        string? command,
        int limit,
        TimeSpan timeout)
    {
        if (!RemoteProbeScheduler.IsWellFormedId(id))
        {
            return "its id is not well formed";
        }

        if (operatingSystem is not (ServerOperatingSystem.Linux or ServerOperatingSystem.MacOS))
        {
            return "its operating system is not Linux or macOS";
        }

        var scriptReason = ValidateScript(command);
        if (scriptReason is not null)
        {
            return scriptReason;
        }

        if (limit < 1 || limit > RemoteActionLimits.MaxOutputLimitBytes)
        {
            return "its output limit is out of range";
        }

        return timeout <= TimeSpan.Zero || timeout > RemoteActionLimits.MaxTimeout
            ? "its timeout is out of range"
            : null;
    }

    /// <summary>The script rules alone. Also checked again by the SSH layer on the exact command it sends.</summary>
    public static string? ValidateScript(string? command)
    {
        if (string.IsNullOrWhiteSpace(command) || command.Length > RemoteProbeLimits.MaxCommandLength)
        {
            return "its script is empty or too long";
        }

        if (command.Any(character => char.IsControl(character) || RemoteProbeScheduler.IsLineOrParagraphSeparator(character)))
        {
            return "its script is not one line or has a control character";
        }

        return command.Contains('\'') || command.Contains('\\') || command.Contains('!')
            ? "its script has a single quote, a backslash or an exclamation mark"
            : null;
    }
}

/// <summary>One accepted action, with the values read once at start. The payload is a private, read-only copy.</summary>
public sealed record RemoteActionRegistration(
    string Id,
    ServerOperatingSystem OperatingSystem,
    string Command,
    ReadOnlyMemory<byte> Payload,
    int OutputLimitBytes,
    TimeSpan Timeout)
{
    /// <summary>Never prints the script or the payload.</summary>
    public override string ToString() =>
        $"RemoteActionRegistration {{ Id = {Id}, OperatingSystem = {OperatingSystem}, PayloadBytes = {Payload.Length} }}";
}
