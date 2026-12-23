#if DEBUG
using ServerMonitor.App.Qa;
#endif
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Architecture;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// SVA-21 PR 0. The Debug-only --qa-layout-probe modifier: exact, no value, at most once, only with --qa-overview and
/// --qa-start=settings; refused alone and refused malformed; never on in Release.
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
        new[] { Exe, "--qa-start=settings", "--qa-layout-probe" }
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void Malformed_OrOffSettings_IsRefused_AndNeverOn(string[] args)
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
    public void Isolation_TheFlagIsAModifier_AllowedOnlyOnTheOverviewSettingsLaunch()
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

    /// <summary>The probe runs only from the Debug start hook, right after the shell start that opened Settings.</summary>
    [Fact]
    public void TheProbe_StartsOnlyInsideTheDebugShellStartHook()
    {
        var source = File.ReadAllText(AppSourceTree.Full("MainWindow.xaml.cs"));
        var start = source.IndexOf("Qa.QaShellStartup.ApplyStartAsync(", StringComparison.Ordinal);
        var debug = source.LastIndexOf("#if DEBUG", start, StringComparison.Ordinal);
        var probe = source.IndexOf("Qa.QaLayoutProbe.RunAndExitAsync(this)", StringComparison.Ordinal);
        var end = source.IndexOf("#endif", start, StringComparison.Ordinal);

        Assert.True(debug >= 0 && start > debug && probe > start && probe < end, "the probe must run after ApplyStartAsync, inside its #if DEBUG block");
        // Exactly its request check and its start: no other path into the probe.
        Assert.Equal(2, source.Split("Qa.QaLayoutProbe.").Length - 1);
    }
#endif
}
