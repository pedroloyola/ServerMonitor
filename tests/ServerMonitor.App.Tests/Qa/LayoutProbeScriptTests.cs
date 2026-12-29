using System.Diagnostics;
using System.Text.RegularExpressions;
using ServerMonitor.App.Tests.Architecture;

namespace ServerMonitor.App.Tests.Qa;

/// <summary>
/// SVA-21 PR 0. tools/qa/Invoke-LayoutProbe.ps1 changes the session text scale, so it must refuse anywhere but a
/// disposable GitHub-hosted runner. The guard runs in pwsh with -GuardOnly (no registry access, no launch), under each
/// environment a developer machine or a self-hosted runner could present; the source order proves nothing touches the
/// registry before the guard; and the CI step can neither fail the job nor run on another kind of runner.
/// </summary>
public sealed partial class LayoutProbeScriptTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(AppSourceTree.AppRoot, "..", ".."));

    private static readonly string Script = Path.Combine(Root, "tools", "qa", "Invoke-LayoutProbe.ps1");

    private static readonly Dictionary<string, string?> HostedRunner = new()
    {
        ["GITHUB_ACTIONS"] = "true",
        ["CI"] = "true",
        ["RUNNER_ENVIRONMENT"] = "github-hosted"
    };

    public static TheoryData<string, string?, bool, string> Refusals => new()
    {
        { "RUNNER_ENVIRONMENT", "self-hosted", true, "not github-hosted" },
        { "RUNNER_ENVIRONMENT", null, true, "not github-hosted" },
        { "RUNNER_ENVIRONMENT", "GitHub-Hosted", true, "not github-hosted" },
        { "GITHUB_ACTIONS", null, true, "not an Actions runner" },
        { "GITHUB_ACTIONS", "1", true, "not an Actions runner" },
        { "CI", null, true, "CI is not true" },
        { "CI", "false", true, "CI is not true" },
        { "RUNNER_ENVIRONMENT", "github-hosted", false, "needs -OnDisposableRunner" }
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void TheGuard_RefusesEveryOtherEnvironment(string variable, string? value, bool onDisposableRunner, string reason)
    {
        var environment = new Dictionary<string, string?>(HostedRunner) { [variable] = value };

        var output = RunGuard(environment, onDisposableRunner);

        Assert.Contains("Layout probe refused", output, StringComparison.Ordinal);
        Assert.Contains(reason, output, StringComparison.Ordinal);
        Assert.DoesNotContain("ALLOWED", output, StringComparison.Ordinal);
    }

    [Fact]
    public void TheGuard_AllowsOnlyTheHostedRunner_OnWindows()
    {
        var output = RunGuard(HostedRunner, onDisposableRunner: true);

        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("ALLOWED", output.Trim());
        }
        else
        {
            Assert.Contains("not Windows", output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NothingTouchesTheRegistry_BeforeTheGuard_AndTheOriginalIsRestoredInFinally()
    {
        var source = File.ReadAllText(Script);
        var guard = source.IndexOf("if ($refusal) { throw \"Layout probe refused: $refusal\" }", StringComparison.Ordinal);
        var guardOnly = source.IndexOf("if ($GuardOnly) { 'ALLOWED'; return }", StringComparison.Ordinal);
        var registry = RegistryWrite().Matches(source).Select(match => match.Index).ToList();
        var finallyBlock = source.IndexOf("finally {", StringComparison.Ordinal);

        Assert.True(guard > 0 && guardOnly > guard, "the guard and the -GuardOnly return must come first");
        Assert.NotEmpty(registry);
        Assert.All(registry, index => Assert.True(index > guardOnly, "a registry write precedes the guard"));
        Assert.Contains("Remove-ItemProperty -Path $key -Name $name", source[finallyBlock..], StringComparison.Ordinal);
        Assert.Contains("Set-ItemProperty -Path $key -Name $name -Value $original", source[finallyBlock..], StringComparison.Ordinal);
    }

    /// <summary>A fresh hosted runner has no TextScaleFactor value; under StrictMode a direct property read throws.</summary>
    [Fact]
    public void TheOriginalValue_IsReadWithoutAssumingItExists()
    {
        var source = File.ReadAllText(Script);
        Assert.DoesNotContain("-ErrorAction SilentlyContinue).$name", source, StringComparison.Ordinal);
        Assert.Contains("$existing.PSObject.Properties[$name]", source, StringComparison.Ordinal);
    }

    /// <summary>
    /// The probe runs under StrictMode; Start-QaApp.ps1 does not. Its launch rules, given the probe's own arguments, must
    /// not throw a StrictMode error when called the way the probe calls it (the first hosted run failed exactly there).
    /// </summary>
    [Fact]
    public void TheLaunch_RunsWithoutStrictMode_AndTheLauncherAcceptsTheProbeArguments()
    {
        var source = File.ReadAllText(Script);
        var function = source.IndexOf("function Invoke-QaLaunch(", StringComparison.Ordinal);
        Assert.True(function > 0, "Invoke-QaLaunch is missing");
        var body = source[function..source.IndexOf("\n}", function, StringComparison.Ordinal)];
        Assert.Contains("Set-StrictMode -Off", body, StringComparison.Ordinal);
        Assert.Contains("$app = Invoke-QaLaunch $launcher $Exe $arguments", source, StringComparison.Ordinal);
        Assert.DoesNotContain("& $launcher ", source, StringComparison.Ordinal); // every launch goes through Invoke-QaLaunch

        var launcher = Path.Combine(Root, "tools", "qa", "Start-QaApp.ps1").Replace("'", "''", StringComparison.Ordinal);
        var exe = Path.Combine(Path.GetTempPath(), "no-such-dir", "ServerMonitor.App.exe").Replace("'", "''", StringComparison.Ordinal);
        // The tours as the script lists them, so a launch added there is checked here too.
        var tours = Tour().Matches(source).Select(match => match.Groups["arguments"].Value).ToList();
        Assert.Equal(9, tours.Count);
        Assert.All(tours, tour => Assert.Contains("'--qa-layout-probe', '--qa-reduced-motion'", tour, StringComparison.Ordinal));
        Assert.Contains("$arguments += \"--qa-ui-language=$($launch.Language)\"", source, StringComparison.Ordinal);
        var command = "Set-StrictMode -Version Latest; $ErrorActionPreference = 'Stop'; "
            + "function Invoke-QaLaunch([string]$l, [string]$e, [string[]]$a) { Set-StrictMode -Off; & $l -Exe $e -Arguments $a -ValidateOnly }; "
            + "foreach ($tour in " + string.Join(", ", tours.Select(tour => $"@{{ A = @({tour}) }}")) + ") { "
            + "try { Invoke-QaLaunch '" + launcher + "' '" + exe + "' ($tour.A + @('--qa-ui-language=pt-PT')) } "
            + "catch { 'REFUSED: ' + $_.Exception.Message } }";

        var output = RunPwsh(command, new Dictionary<string, string?>());

        // Every tour gets past the argument rules: what is left to refuse is the made-up executable.
        Assert.DoesNotContain("cannot be found on this object", output, StringComparison.Ordinal);
        Assert.DoesNotContain("--qa-", output, StringComparison.Ordinal);
        Assert.Equal(tours.Count, output.Split("REFUSED: ").Length - 1);
    }

    /// <summary>
    /// SVA-73. The scale is the session's, so scales stay one after the other and only the launches inside one run side by
    /// side; what the budget leaves out is named; and the budget ends before the CI step does, so the summary is written.
    /// </summary>
    [Fact]
    public void TheScalesRunInTurn_AndALaunchLeftOutIsReported()
    {
        var source = File.ReadAllText(Script);

        Assert.Single(Regex.Matches(source, "-Parallel \\{"));
        var scales = source.IndexOf("foreach ($scale in $Scales) {", StringComparison.Ordinal);
        var write = source.IndexOf("Set-ItemProperty -Path $key -Name $name -Value $scale", StringComparison.Ordinal);
        var parallel = source.IndexOf("-Parallel {", StringComparison.Ordinal);
        Assert.True(scales > 0 && write > scales && parallel > write, "the scale must be set before, and outside, the parallel launches");
        Assert.Contains("NOT MEASURED: the time budget ran out", source, StringComparison.Ordinal);
        var budget = int.Parse(Regex.Match(source, @"\[int\]\$BudgetSeconds = (\d+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(budget, 60, 165);
    }

    /// <summary>SVA-73. The budget's clock starts before the type compilations, so it covers the whole step, not only the launches.</summary>
    [Fact]
    public void TheBudgetClock_StartsAfterTheGuard_AndBeforeAnyWork()
    {
        var source = File.ReadAllText(Script);
        var guardOnly = source.IndexOf("if ($GuardOnly) { 'ALLOWED'; return }", StringComparison.Ordinal);
        var watch = source.IndexOf("$watch = [Diagnostics.Stopwatch]::StartNew()", StringComparison.Ordinal);
        var firstType = source.IndexOf("Add-Type", StringComparison.Ordinal);

        Assert.Single(Regex.Matches(source, @"Stopwatch\]::StartNew\(\)"));
        Assert.True(watch > guardOnly && watch < firstType, "the clock must start after the guard and before the first Add-Type");
    }

    /// <summary>
    /// SVA-73. The runner's display is set only after the guard, by a dynamic change (flags 0, nothing saved), and put
    /// back in finally; the summary says which display it measured on.
    /// </summary>
    [Fact]
    public void TheDisplay_ChangesOnlyAfterTheGuard_AndIsResetInFinally()
    {
        var source = File.ReadAllText(Script);
        var guardOnly = source.IndexOf("if ($GuardOnly) { 'ALLOWED'; return }", StringComparison.Ordinal);
        var change = source.IndexOf("[LayoutProbe.Display]::ChangeDisplaySettings([ref]$target, 0)", StringComparison.Ordinal);
        var call = source.IndexOf("$display = Set-ProbeDisplay", StringComparison.Ordinal);
        var finallyBlock = source.IndexOf("finally {", StringComparison.Ordinal);

        Assert.True(change > guardOnly && call > guardOnly, "the display changes before the guard");
        Assert.True(call < finallyBlock, "the display is set outside the try whose finally resets it");
        Assert.Contains("if ($display.Changed) { [void][LayoutProbe.Display]::ResetDisplaySettings([IntPtr]::Zero, 0) }", source[finallyBlock..], StringComparison.Ordinal);
        Assert.Contains("Display: $($display.Note)", source, StringComparison.Ordinal);
    }

    /// <summary>
    /// SVA-73. PowerShell passes $null to a string parameter as "", and EnumDisplaySettings("") names no device, so the
    /// display was never read ("display mode unknown" in run 51357245336). Every call passes the real null.
    /// </summary>
    [Fact]
    public void TheDisplay_IsReadWithTheRealNull_NotAnEmptyDeviceName()
    {
        var source = File.ReadAllText(Script);

        Assert.DoesNotContain("EnumDisplaySettings($null", source, StringComparison.Ordinal);
        Assert.Equal(2, source.Split("EnumDisplaySettings([NullString]::Value, ").Length - 1);
    }

    /// <summary>
    /// SVA-73. A crash is written with its exit code in hex, the app's record (type, HRESULT, frames, stage) and is listed as
    /// a crash even when a second try measured; an incomplete run opens with INCOMPLETE.
    /// </summary>
    [Fact]
    public void ACrash_IsListedInHex_WithTheAppsRecord_AndTheRunSaysItIsIncomplete()
    {
        var source = File.ReadAllText(Script);
        Assert.Contains("if (-not $hasReport -or ($code -ne 0 -and $code -ne 3)) {", source, StringComparison.Ordinal);
        Assert.Contains("- CRASH $($run.Scale) % $($run.Language) $($run.Tour) ($outcome)", source, StringComparison.Ordinal);
        Assert.Contains("$headline = \"INCOMPLETE: ", source, StringComparison.Ordinal);
        Assert.Contains("::warning title=Layout probe incomplete::", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Retried", source, StringComparison.Ordinal);

        var directory = Path.Combine(Path.GetTempPath(), "sva73-crash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "layout-probe-crash.json"), """
                {"Schema":"serveralyzer.qa.layout-probe-crash/1","GeneratedAtUtc":"2026-01-01T00:00:00Z","Source":"xaml","Stage":"FirstRun.2 Wide",
                 "Exceptions":[{"Type":"System.Runtime.InteropServices.COMException","HResult":"0x8000FFFF","Frames":["at A.B()","at C.D()"]},
                               {"Type":"System.InvalidOperationException","HResult":"0x80131509","Frames":[]}]}
                """);
            var path = Script.Replace("'", "''", StringComparison.Ordinal);
            var folder = directory.Replace("'", "''", StringComparison.Ordinal);
            var command = "$ast = [System.Management.Automation.Language.Parser]::ParseFile('" + path + "', [ref]$null, [ref]$null); "
                + "$f = $ast.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $args[0].Name -eq 'Get-CrashNote' }, $true)[0]; "
                + "Invoke-Expression $f.Extent.Text; Set-StrictMode -Version Latest; "
                + "Get-CrashNote 1 -1073741189 $false '" + folder + "' 1 ([datetime]::Now)";

            var output = RunPwsh(command, new Dictionary<string, string?>());

            Assert.Contains("attempt 1: exit 0xC000027B, no report", output, StringComparison.Ordinal);
            Assert.Contains("app (xaml) at 'FirstRun.2 Wide': System.Runtime.InteropServices.COMException 0x8000FFFF <- System.InvalidOperationException 0x80131509", output, StringComparison.Ordinal);
            Assert.Contains("stack: at A.B() | at C.D()", output, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// SVA-83. A launch killed for not exiting in time stays NOT MEASURED (so the run is INCOMPLETE), and its line says the
    /// probe's last stage, how long it had been there and whether the report was written. Only the probe's own names reach
    /// the public summary: a field with anything else shows as '?'.
    /// </summary>
    [Fact]
    public void AKilledLaunch_StaysNotMeasured_AndSaysItsLastStage_WithOnlySafeNames()
    {
        var source = File.ReadAllText(Script);
        Assert.Contains("throw \"NOT MEASURED: no exit within $timeout s; $stageNote\"", source, StringComparison.Ordinal);
        Assert.Contains("${function:Get-StageNote} = $using:stageFunction", source, StringComparison.Ordinal);
        var kill = source.IndexOf("Stop-Process -Id $app.Pid -Force", StringComparison.Ordinal);
        var note = source.IndexOf("$stageNote = Get-StageNote", StringComparison.Ordinal);
        Assert.True(kill > 0 && note > kill, "the stage is read after the launch is stopped");

        var directory = Path.Combine(Path.GetTempPath(), "sva83-stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var stageFile = Path.Combine(directory, "layout-probe-stage.json");
            string Note(string? stage, bool report)
            {
                if (stage is null) File.Delete(stageFile);
                else File.WriteAllText(stageFile, stage);
                if (report) File.WriteAllText(Path.Combine(directory, "layout-probe.json"), "{}");
                var command = "$ast = [System.Management.Automation.Language.Parser]::ParseFile('" + Script.Replace("'", "''", StringComparison.Ordinal) + "', [ref]$null, [ref]$null); "
                    + "$f = $ast.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $args[0].Name -eq 'Get-StageNote' }, $true)[0]; "
                    + "Invoke-Expression $f.Extent.Text; Set-StrictMode -Version Latest; "
                    + "Get-StageNote '" + directory.Replace("'", "''", StringComparison.Ordinal) + "' ([datetime]::new(2026, 1, 1, 0, 0, 37, 500, [DateTimeKind]::Utc))";
                return RunPwsh(command, new Dictionary<string, string?>()).Trim();
            }

            Assert.Equal(
                "last stage 'Overview minimum settle' at 544 DIPs, 37.5 s there; no report",
                Note("""{"Schema":"serveralyzer.qa.layout-probe-stage/1","Screen":"Overview","Width":"minimum","WidthDips":544,"Step":"settle","StartedAtUtc":"2026-01-01T00:00:00.0000000Z"}""", report: false));
            var unsafeNote = Note("""{"Screen":"C:\\Users\\ana\\casa 01","Width":"wide","WidthDips":"x","Step":"exit"}""", report: true);
            Assert.Equal("last stage '? wide exit', for an unknown time; report written", unsafeNote);
            Assert.Equal("the stage record could not be read; report written", Note("not json", report: true));
            Assert.Equal("no stage record; report written", Note(null, report: true));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// SVA-83. A Narrow width the app skipped for reaching the minimum's state is listed on its screen's row with how many
    /// launches skipped it, and the expected captures leave it out; a screen measured at every width expects them all.
    /// </summary>
    [Fact]
    public void ASkippedWidth_IsListedPerScreen_AndLeftOutOfTheExpectedCaptures()
    {
        var path = Script.Replace("'", "''", StringComparison.Ordinal);
        var command = "$ErrorActionPreference = 'Stop'; Set-StrictMode -Version Latest; "
            + "$source = Get-Content -LiteralPath '" + path + "' -Raw; "
            + "$tail = $source.Substring($source.IndexOf('# A finding is the same one at another scale')); "
            + "$Scales = @(100); $Languages = @('en-US'); $tours = @('overview'); $ParallelLaunches = 6; "
            + "$watch = [Diagnostics.Stopwatch]::StartNew(); $display = [pscustomobject]@{ Changed = $false; Note = 'test' }; "
            + "$cap = { param($s, $w, $st) [pscustomobject]@{ Screen = $s; Width = $w; Client = '544x900'; State = $st; Texts = 3 } }; "
            + "$runs = [System.Collections.Generic.List[object]]::new(); "
            + "$runs.Add([pscustomobject]@{ Scale = 100; Language = 'en-US'; Tour = 'overview'; SeenScale = 1.0; Seconds = 20; Error = $null; Crashes = @(); MeasuredOn = 1; WidthsPerScreen = 3; "
            + "Captures = @((& $cap 'Overview' 'minimum' 'Narrow'), (& $cap 'Overview' 'wide' 'Wide'), (& $cap 'Sidebar' 'minimum' $null), (& $cap 'Sidebar' 'narrow' $null), (& $cap 'Sidebar' 'wide' $null)); "
            + "Skipped = @([pscustomobject]@{ Screen = 'Overview'; Width = 'narrow'; State = 'Narrow'; SameAs = 'minimum' }); Findings = @() }); "
            + "Invoke-Expression $tail";

        var output = RunPwsh(command, new Dictionary<string, string?>());

        Assert.Contains("| Screen | Scale | Measured | Texts | States | Skipped |", output, StringComparison.Ordinal);
        Assert.Contains("| Overview | 100 % | 2 of 2 | 6 | minimum 544x900=Narrow, wide 544x900=Wide | narrow=Narrow (same as minimum) x1 |", output, StringComparison.Ordinal);
        Assert.Contains("| Sidebar | 100 % | 3 of 3 | 9 | minimum 544x900=-, narrow 544x900=-, wide 544x900=- | - |", output, StringComparison.Ordinal);
        Assert.Contains("Complete: all 1 launches", output, StringComparison.Ordinal);
    }

    /// <summary>The probe never gates a merge: informational, time-boxed, and only on the hosted windows-latest job.</summary>
    [Fact]
    public void TheCiStep_CannotFailTheJob_AndRunsOnlyOnAHostedRunner()
    {
        var workflows = Directory.EnumerateFiles(Path.Combine(Root, ".github", "workflows"), "*.yml")
            .Where(file => File.ReadAllText(file).Contains("Invoke-LayoutProbe.ps1", StringComparison.Ordinal))
            .ToList();
        var workflow = File.ReadAllText(Assert.Single(workflows));
        Assert.Equal("ci.yml", Path.GetFileName(workflows[0]));

        var step = StepNamed().Match(workflow);
        Assert.True(step.Success, "the 'Layout probe (informational)' step was not found");
        var body = step.Value;
        Assert.Contains("continue-on-error: true", body, StringComparison.Ordinal);
        var minutes = int.Parse(Regex.Match(body, @"timeout-minutes:\s*(\d+)\s").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(minutes, 1, 4);
        // SVA-73: the script's own budget ends at least a minute before the step is killed, so its summary is always written.
        var budget = int.Parse(Regex.Match(File.ReadAllText(Script), @"\[int\]\$BudgetSeconds = (\d+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(budget + 60 <= minutes * 60, $"budget {budget} s leaves under a minute before the {minutes}-minute step limit");
        Assert.Contains("-OnDisposableRunner", body, StringComparison.Ordinal);

        var job = workflow[..step.Index];
        var runsOn = RunsOn().Matches(job).Last().Groups[1].Value.Trim();
        Assert.Equal("windows-latest", runsOn);
    }

    private static string RunGuard(IReadOnlyDictionary<string, string?> environment, bool onDisposableRunner)
    {
        // The refusal message is printed whole on one line (pwsh's own error view wraps and colours it).
        var call = "& '" + Script.Replace("'", "''", StringComparison.Ordinal) + "' -GuardOnly" + (onDisposableRunner ? " -OnDisposableRunner" : string.Empty);
        return RunPwsh("try { " + call + " } catch { 'REFUSED: ' + $_.Exception.Message }", environment);
    }

    private static string RunPwsh(string command, IReadOnlyDictionary<string, string?> environment)
    {
        var start = new ProcessStartInfo("pwsh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command })
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in environment)
        {
            if (value is null)
            {
                start.Environment.Remove(name);
            }
            else
            {
                start.Environment[name] = value;
            }
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("pwsh did not start");
        var errorTask = process.StandardError.ReadToEndAsync(); // read both streams at once: no pipe deadlock
        var output = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(60_000))
        {
            process.Kill();
            Assert.Fail("pwsh did not finish");
        }

        return output + errorTask.Result;
    }

    [GeneratedRegex(@"^\s+'[a-z-]+'\s*\{ \$arguments = @\((?<arguments>'--qa-[^)]+)\) \}", RegexOptions.Multiline)]
    private static partial Regex Tour();

    [GeneratedRegex(@"Set-ItemProperty|New-ItemProperty|New-Item\s|Remove-ItemProperty|SendMessageTimeout\(")]
    private static partial Regex RegistryWrite();

    [GeneratedRegex(@"- name: Layout probe \(informational\)\r?\n(?:[ ]{8,}\S.*\r?\n)+")]
    private static partial Regex StepNamed();

    [GeneratedRegex(@"runs-on:\s*(.+)")]
    private static partial Regex RunsOn();
}
