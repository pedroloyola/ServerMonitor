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
        Assert.Equal(8, tours.Count);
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
        Assert.Matches(@"timeout-minutes:\s*[1-3]\s", body);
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
