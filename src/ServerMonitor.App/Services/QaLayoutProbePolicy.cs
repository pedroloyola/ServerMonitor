namespace ServerMonitor.App.Services;

/// <summary>
/// SVA-21 PR 0, SVA-73. The Debug-only <c>--qa-layout-probe</c> modifier: the app walks the screens of the harness it was
/// started with (<see cref="QaLayoutProbeTour"/>), measures every visible text at a Narrow and a Wide window, writes
/// <c>layout-probe.json</c> into its per-process QA folder and exits. It reads the layout only; it never changes a system setting (the text scale is set, if at all, by
/// tools/qa/Invoke-LayoutProbe.ps1, and only on a disposable GitHub-hosted runner).
/// Strict, like <see cref="QaReducedMotionPolicy"/>: exactly the lower-case flag, no value, at most once, and only next to
/// one of the launches <see cref="Tour"/> knows; anything else is refused, never silently ignored.
/// Compiled in every configuration so a test can prove the Release guard: with <c>isDebugBuild: false</c> it is never on.
/// </summary>
public static class QaLayoutProbePolicy
{
    public const string LaunchFlag = "--qa-layout-probe";

    /// <summary>The report's file name inside the launch's per-process QA folder.</summary>
    public const string ReportFileName = "layout-probe.json";

    /// <summary>Why a launch outside <see cref="Tour"/> is refused (Start-QaApp.ps1 says the same).</summary>
    public const string WrongLaunch = LaunchFlag + " only applies to one of --qa-overview (with --qa-start=settings, or with --qa-overview-scenario=first-run and no --qa-start), --qa-editor (with its --qa-start), --qa-history, --qa-workloads or --qa-compact (with no --qa-start).";

    private const string StartFlag = "--qa-start";
    private const string ScenarioFlag = "--qa-overview-scenario";

    private static readonly (string Flag, QaLayoutProbeTour Tour)[] Harnesses =
    [
        ("--qa-overview", QaLayoutProbeTour.Overview),
        ("--qa-editor", QaLayoutProbeTour.Editor),
        ("--qa-history", QaLayoutProbeTour.History),
        ("--qa-workloads", QaLayoutProbeTour.Workloads),
        ("--qa-compact", QaLayoutProbeTour.Compact),
    ];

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
        return Tour(commandLineArgs) is null ? WrongLaunch : null;
    }

    /// <summary>
    /// SVA-73. Which screens the launch can show, from its harness: exactly one of the five, and only with the start each
    /// one needs. Null when the probe has nothing to measure there.
    /// </summary>
    public static QaLayoutProbeTour? Tour(IReadOnlyList<string> commandLineArgs)
    {
        ArgumentNullException.ThrowIfNull(commandLineArgs);
        var harnesses = Harnesses.Where(harness => commandLineArgs.Contains(harness.Flag, StringComparer.Ordinal)).ToList();
        if (harnesses.Count != 1) return null;
        var starts = Occurrences(commandLineArgs, StartFlag);
        switch (harnesses[0].Tour)
        {
            case QaLayoutProbeTour.Overview when starts.Count == 1:
                return starts[0] == StartFlag + "=settings" ? QaLayoutProbeTour.Overview : null;
            case QaLayoutProbeTour.Overview:
                return starts.Count == 0 && Occurrences(commandLineArgs, ScenarioFlag) is [ScenarioFlag + "=first-run"]
                    ? QaLayoutProbeTour.FirstRun
                    : null;
            case QaLayoutProbeTour.Editor:
                return starts.Count == 1 && starts[0].StartsWith(StartFlag + "=editor-", StringComparison.Ordinal)
                    ? QaLayoutProbeTour.Editor
                    : null;
            default:
                return starts.Count == 0 ? harnesses[0].Tour : null;
        }
    }

    // QaShellStartup takes --qa-start only as 'flag=value', once (it refuses every other shape on its own).
    private static List<string> Occurrences(IReadOnlyList<string> args, string flag) =>
        args.Where(a => a == flag || a.StartsWith(flag + "=", StringComparison.Ordinal)).ToList();
}

/// <summary>SVA-73. The screens one probe launch walks (see QaLayoutProbe).</summary>
public enum QaLayoutProbeTour
{
    /// <summary>Settings, Data, the overview with the sidebar, Servers and three Server Detail states.</summary>
    Overview,

    /// <summary>The three onboarding steps of a first run.</summary>
    FirstRun,

    /// <summary>The server editor, as its own start opened it (add, SSH import or edit).</summary>
    Editor,

    /// <summary>History with data and with its store unavailable.</summary>
    History,

    /// <summary>Services and containers with problems and with Docker refused.</summary>
    Workloads,

    /// <summary>The Compact window at its two width limits.</summary>
    Compact,
}
