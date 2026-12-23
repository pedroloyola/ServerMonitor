namespace ServerMonitor.App.Services;

/// <summary>
/// SVA-21 PR 0 (spike). The Debug-only <c>--qa-layout-probe</c> modifier: after the overview harness opens Settings, the
/// app measures every visible text at a Narrow and a Wide window, writes <c>layout-probe.json</c> into its per-process QA
/// folder and exits. It reads the layout only; it never changes a system setting (the text scale is set, if at all, by
/// tools/qa/Invoke-LayoutProbe.ps1, and only on a disposable GitHub-hosted runner).
/// Strict, like <see cref="QaReducedMotionPolicy"/>: exactly the lower-case flag, no value, at most once, and only next to
/// <c>--qa-overview</c> with <c>--qa-start=settings</c>; anything else is refused, never silently ignored.
/// Compiled in every configuration so a test can prove the Release guard: with <c>isDebugBuild: false</c> it is never on.
/// </summary>
public static class QaLayoutProbePolicy
{
    public const string LaunchFlag = "--qa-layout-probe";

    /// <summary>The report's file name inside the launch's per-process QA folder.</summary>
    public const string ReportFileName = "layout-probe.json";

    private const string OverviewFlag = "--qa-overview";
    private const string StartFlag = "--qa-start";
    private const string StartValue = "settings";

    /// <summary>True only in Debug, for a well-formed launch that carries the exact flag once.</summary>
    public static bool IsRequested(IReadOnlyList<string> commandLineArgs, bool isDebugBuild)
    {
        ArgumentNullException.ThrowIfNull(commandLineArgs);
        return isDebugBuild
            && Refusal(commandLineArgs) is null
            && commandLineArgs.Contains(LaunchFlag, StringComparer.Ordinal);
    }

    /// <summary>Null when the flag is absent or well-formed; otherwise why the launch must be refused.</summary>
    public static string? Refusal(IReadOnlyList<string> commandLineArgs)
    {
        ArgumentNullException.ThrowIfNull(commandLineArgs);
        var mentions = commandLineArgs
            .Where(argument => string.Equals(argument.Split('=', 2)[0], LaunchFlag, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (mentions.Count == 0) return null;
        if (mentions.Any(argument => !string.Equals(argument, LaunchFlag, StringComparison.Ordinal)))
        {
            return $"{LaunchFlag} takes no value and must be written exactly '{LaunchFlag}'.";
        }

        if (mentions.Count > 1) return $"{LaunchFlag} may be given at most once.";
        return commandLineArgs.Contains(OverviewFlag, StringComparer.Ordinal) && StartsOnSettings(commandLineArgs)
            ? null
            : $"{LaunchFlag} only applies to {OverviewFlag} with {StartFlag}={StartValue}.";
    }

    // QaShellStartup takes --qa-start only as 'flag=value', once (it refuses every other shape on its own).
    private static bool StartsOnSettings(IReadOnlyList<string> args) =>
        args.Count(a => a == StartFlag || a.StartsWith(StartFlag + "=", StringComparison.Ordinal)) == 1
        && args.Contains(StartFlag + "=" + StartValue, StringComparer.Ordinal);
}
