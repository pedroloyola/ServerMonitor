#if DEBUG
using ServerMonitor.App.Qa;
#endif
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Architecture;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// SVA-21 PR 0, SVA-73. The Debug-only --qa-layout-probe modifier: exact, no value, at most once, only on a launch the probe
/// has screens for; refused alone and refused malformed; never on in Release.
/// </summary>
public sealed class QaLayoutProbePolicyTests
{
    private const string Exe = @"C:\fixture\ServerMonitor.App.exe";

    private static readonly string[] Valid = [Exe, "--qa-overview", "--qa-backup=ok", "--qa-start=settings", "--qa-layout-probe"];

    [Fact]
    public void Release_IsNeverOn()
    {
        Assert.False(QaLayoutProbePolicy.IsRequested(Valid, isDebugBuild: false));
    }

    [Fact]
    public void Debug_TheExactFlagOnSettings_IsOn()
    {
        Assert.Null(QaLayoutProbePolicy.Refusal(Valid));
        Assert.True(QaLayoutProbePolicy.IsRequested(Valid, isDebugBuild: true));
        Assert.False(QaLayoutProbePolicy.IsRequested([Exe, "--qa-overview", "--qa-backup=ok", "--qa-start=settings"], isDebugBuild: true));
    }

    public static TheoryData<string[]> Refused => new()
    {
        new[] { Exe, "--qa-overview", "--qa-start=settings", "--qa-layout-probe=1" },
        new[] { Exe, "--qa-overview", "--qa-start=settings", "--qa-layout-probe=" },
        new[] { Exe, "--qa-overview", "--qa-start=settings", "--QA-LAYOUT-PROBE" },
        new[] { Exe, "--qa-overview", "--qa-start=settings", "--qa-layout-probe", "--qa-layout-probe" },
        new[] { Exe, "--qa-layout-probe" },
        new[] { Exe, "--qa-health", "--qa-layout-probe" },
        new[] { Exe, "--qa-overview", "--qa-layout-probe" },
        new[] { Exe, "--qa-overview", "--qa-start=overview", "--qa-layout-probe" },
        new[] { Exe, "--qa-overview", "--qa-start", "settings", "--qa-layout-probe" },
        new[] { Exe, "--qa-overview", "--qa-start=settings", "--qa-start=settings", "--qa-layout-probe" },
        new[] { Exe, "--qa-overview", "--qa-start=settings-data", "--qa-layout-probe" },
        new[] { Exe, "--qa-start=settings", "--qa-layout-probe" },
        // SVA-73: a harness the probe knows, without the start it needs or with one it cannot have.
        new[] { Exe, "--qa-overview", "--qa-overview-scenario=detail", "--qa-layout-probe" },
        new[] { Exe, "--qa-overview", "--qa-overview-scenario", "first-run", "--qa-layout-probe" },
        new[] { Exe, "--qa-editor", "--qa-layout-probe" },
        new[] { Exe, "--qa-editor", "--qa-start=settings", "--qa-layout-probe" },
        new[] { Exe, "--qa-history", "--qa-start=history", "--qa-layout-probe" },
        new[] { Exe, "--qa-compact", "--qa-start=settings", "--qa-layout-probe" },
        new[] { Exe, "--qa-history", "--qa-workloads", "--qa-layout-probe" }
    };

    public static TheoryData<string, string[]> Tours => new()
    {
        { "Overview", ["--qa-overview", "--qa-backup=ok", "--qa-overview-scenario=detail", "--qa-start=settings"] },
        { "FirstRun", ["--qa-overview", "--qa-backup=ok", "--qa-overview-scenario=first-run"] },
        { "Editor", ["--qa-editor", "--qa-backup=ok", "--qa-start=editor-add"] },
        { "Editor", ["--qa-editor", "--qa-backup=ok", "--qa-editor-seed=direct", "--qa-start=editor-edit:1"] },
        { "History", ["--qa-history"] },
        { "Workloads", ["--qa-workloads"] },
        { "Compact", ["--qa-compact"] }
    };

    [Theory]
    [MemberData(nameof(Tours))]
    public void EachHarness_HasItsTour_InDebugOnly(string tour, string[] args)
    {
        string[] launch = [Exe, .. args, "--qa-layout-probe", "--qa-reduced-motion", "--qa-ui-language=pt-PT"];

        Assert.Null(QaLayoutProbePolicy.Refusal(launch));
        Assert.Equal(tour, QaLayoutProbePolicy.Tour(launch)?.ToString());
        Assert.True(QaLayoutProbePolicy.IsRequested(launch, isDebugBuild: true));
        Assert.False(QaLayoutProbePolicy.IsRequested(launch, isDebugBuild: false));
#if DEBUG
        Assert.Null(QaStartupIsolation.LaunchRefusal(launch));
#endif
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void Malformed_OrOffItsLaunches_IsRefused_AndNeverOn(string[] args)
    {
        Assert.NotNull(QaLayoutProbePolicy.Refusal(args));
        Assert.False(QaLayoutProbePolicy.IsRequested(args, isDebugBuild: true));
    }

    [Fact]
    public void Absent_IsNotRefused()
    {
        Assert.Null(QaLayoutProbePolicy.Refusal([Exe]));
        Assert.Null(QaLayoutProbePolicy.Refusal([Exe, "--qa-health"]));
        Assert.Null(QaLayoutProbePolicy.Refusal([Exe, "--qa-layout-probes"])); // another (unknown) switch, refused elsewhere
    }

#if DEBUG
    [Fact]
    public void Isolation_TheFlagIsAModifier_NeverAHarness()
    {
        Assert.Contains(QaLayoutProbePolicy.LaunchFlag, QaStartupIsolation.ModifierFlags);
        Assert.DoesNotContain(QaLayoutProbePolicy.LaunchFlag, QaStartupIsolation.HarnessFlags);
        Assert.Null(QaStartupIsolation.LaunchRefusal(Valid));
        Assert.Null(QaStartupIsolation.LaunchRefusal([.. Valid, "--qa-ui-language=pt-BR"]));
        Assert.False(QaStartupIsolation.IsHarnessLaunch([Exe, "--qa-layout-probe"]));
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void Isolation_EveryRefusedForm_IsRefusedAtLaunch(string[] args)
    {
        Assert.NotNull(QaStartupIsolation.LaunchRefusal([.. args, "--qa-backup=ok"]));
    }

    /// <summary>The probe runs only from its own Debug hook, at the end of the shell's startup.</summary>
    [Fact]
    public void TheProbe_StartsOnlyInsideADebugHook_AfterTheStartup()
    {
        var source = File.ReadAllText(AppSourceTree.Full("MainWindow.xaml.cs"));
        var start = source.IndexOf("Qa.QaShellStartup.ApplyStartAsync(", StringComparison.Ordinal);
        var onboarding = source.IndexOf("Onboarding.OnMainWindowShownAsync(normalStart)", StringComparison.Ordinal);
        var probe = source.IndexOf("Qa.QaLayoutProbe.RunAndExitAsync(this, ", StringComparison.Ordinal);
        Assert.True(start > 0 && onboarding > start && probe > onboarding, "the probe must run after the harness's start and the onboarding");

        var debug = source.LastIndexOf("#if DEBUG", probe, StringComparison.Ordinal);
        var end = source.LastIndexOf("#endif", probe, StringComparison.Ordinal);
        var request = source.IndexOf("if (Qa.QaLayoutProbe.IsRequested())", StringComparison.Ordinal);
        Assert.True(debug > end && request > debug && probe > request, "the probe must sit in its own #if DEBUG, behind its request check");
        // Exactly its request check and its start: no other path into the probe.
        Assert.Equal(2, source.Split("Qa.QaLayoutProbe.").Length - 1);
    }
#endif
}
