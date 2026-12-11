using ServerMonitor.Core.Probes;

namespace ServerMonitor.Infrastructure.SSH;

/// <summary>
/// How one registered action is run: ONE exec of <c>sh -c '&lt;script&gt;'</c>, with standard input carrying ONLY the
/// payload, then end of file. The script is one line with no single quote, no backslash and no exclamation mark
/// (<see cref="RemoteActionRegistry"/>), so the login shell passes it to <c>sh</c> as one literal word, whatever that
/// shell is (checked with dash, bash, busybox ash, zsh, ksh, mksh, posh, yash, fish, tcsh and csh by
/// <c>tests/shell/remote-action-payload.sh</c>).
/// <para>
/// Why the script is not on standard input like a probe's: <c>sh -s</c> with the script and then the payload on one
/// standard input loses part of the payload on dash (the <c>/bin/sh</c> of Debian, Ubuntu and Raspberry Pi OS), which
/// reads ahead in blocks. With the script as the command, no shell ever reads standard input, and the script's own
/// <c>cat</c> gets exactly the payload.
/// </para>
/// </summary>
internal static class RemoteActionInvocation
{
    private const string Prefix = "sh -c '";
    private const string Suffix = "'";

    /// <summary>Builds the exec for one action. The payload is copied, so the registration's bytes are never handed out.</summary>
    internal static RemoteReadExec Build(RemoteActionRegistration action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return new RemoteReadExec(
            CommandText(action.Command),
            action.Payload.ToArray(),
            action.OutputLimitBytes,
            action.Timeout,
            RemoteExecKind.Action);
    }

    /// <summary>The exec command for <paramref name="script"/>. Throws, without echoing it, when the script breaks the rules.</summary>
    internal static string CommandText(string script)
    {
        if (RemoteActionRegistry.ValidateScript(script) is not null)
        {
            throw new ArgumentException("The action script does not meet the rules.", nameof(script));
        }

        return Prefix + script + Suffix;
    }

    /// <summary>
    /// True when <paramref name="commandText"/> is exactly what <see cref="CommandText"/> builds for some valid script:
    /// the SSH layer runs nothing else for an exec of kind <see cref="RemoteExecKind.Action"/>.
    /// </summary>
    internal static bool IsActionCommand(string? commandText) =>
        commandText is not null
        && commandText.Length > Prefix.Length + Suffix.Length
        && commandText.StartsWith(Prefix, StringComparison.Ordinal)
        && commandText.EndsWith(Suffix, StringComparison.Ordinal)
        && RemoteActionRegistry.ValidateScript(commandText[Prefix.Length..^Suffix.Length]) is null;
}
