using System.Diagnostics;
using System.Text;
using Renci.SshNet;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.History;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Probes;
using ServerMonitor.Infrastructure.Collectors.Linux;
using ServerMonitor.Infrastructure.Collectors.MacOS;
using ServerMonitor.Infrastructure.SSH;

namespace ServerMonitor.Infrastructure.Tests.SSH;

/// <summary>
/// SVA-71 PR 1 and 2: the PRODUCTION <see cref="SshNetSession"/> collection with the disk list, driven without a server (only
/// the connect and each command are substituted). The list has its own short limit: when it fires, only the list is
/// lost; a caller's cancellation still cancels; and the session still runs phase 2 afterwards.
/// </summary>
public sealed class SshNetSessionDiskListTests
{
    private const string LinuxList =
        "Filesystem Type 1-blocks Used Available Capacity Mounted on\n" +
        "/dev/sda1 ext4 21474836480 10737418240 10200547328 52% /\n";

    // Leaves 0.5 s for the list after the 0.5 s margin: short tests, same code as the 4 s case.
    private static SshOperationDeadline ShortDeadline() => SshOperationDeadline.After(TimeProvider.System, TimeSpan.FromSeconds(1));

    private static SshOperationDeadline LongDeadline() => SshOperationDeadline.After(TimeProvider.System, TimeSpan.FromSeconds(10));

    [Fact]
    public async Task A_hung_linux_list_costs_only_the_list()
    {
        using var harness = new Harness(new Dictionary<string, FakeCommand>
        {
            [LinuxMetricsCommandCatalog.DiskList] = new() { NeverEnds = true },
        });
        var stopwatch = Stopwatch.StartNew();

        var result = await harness.CollectLinuxAsync(ShortDeadline());

        Assert.True(result.IsSuccess);
        var data = result.LinuxMetrics!;
        Assert.NotNull(data.FirstCpuStat);
        Assert.NotNull(data.SecondCpuStat);
        Assert.NotNull(data.MemInfo);
        Assert.NotNull(data.RootFileSystem);
        Assert.Null(data.DiskList);
        await harness.Command(LinuxMetricsCommandCatalog.DiskList).Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), $"took {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task The_list_runs_last_and_only_catalog_commands_run()
    {
        using var harness = new Harness([]);

        var result = await harness.CollectLinuxAsync(LongDeadline());

        Assert.True(result.IsSuccess);
        Assert.Equal(LinuxMetricsCommandCatalog.DiskList, harness.CommandTexts[^1]);
        Assert.All(harness.CommandTexts, text => Assert.Contains(text, LinuxMetricsCommandCatalog.All));
    }

    [Fact]
    public async Task A_caller_cancellation_during_the_list_still_cancels_the_collection()
    {
        using var harness = new Harness(new Dictionary<string, FakeCommand>
        {
            [LinuxMetricsCommandCatalog.DiskList] = new() { NeverEnds = true },
        });
        using var caller = new CancellationTokenSource();
        var stopwatch = new Stopwatch();
        harness.Command(LinuxMetricsCommandCatalog.DiskList).Started += () =>
        {
            stopwatch.Start();
            caller.CancelAfter(TimeSpan.FromMilliseconds(50));
        };

        var result = await harness.CollectLinuxAsync(LongDeadline(), caller.Token);

        Assert.Equal(SshConnectionErrorCode.Cancelled, result.ErrorCode);
        Assert.Null(result.LinuxMetrics);

        // The caller's token reaches the wait itself: without it, this would wait out the list's 4 s limit.
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"took {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task A_command_timeout_on_the_list_costs_only_the_list()
    {
        using var harness = new Harness(new Dictionary<string, FakeCommand>
        {
            [LinuxMetricsCommandCatalog.DiskList] = new() { FailWith = new Renci.SshNet.Common.SshOperationTimeoutException() },
        });

        var result = await harness.CollectLinuxAsync(LongDeadline());

        Assert.True(result.IsSuccess);
        Assert.Null(result.LinuxMetrics!.DiskList);
        Assert.Equal(DiskListStatus.TimedOut, result.LinuxMetrics.DiskListStatus);
        Assert.NotNull(result.LinuxMetrics.MemInfo);
    }

    [Fact]
    public async Task A_hung_list_ends_timed_out()
    {
        using var harness = new Harness(new Dictionary<string, FakeCommand>
        {
            [LinuxMetricsCommandCatalog.DiskList] = new() { NeverEnds = true },
        });

        var result = await harness.CollectLinuxAsync(ShortDeadline());

        Assert.Equal(DiskListStatus.TimedOut, result.LinuxMetrics!.DiskListStatus);
    }

    [Fact]
    public async Task A_paused_list_is_not_run()
    {
        using var harness = new Harness([]);

        var result = await harness.CollectLinuxAsync(LongDeadline() with { DiskListPaused = true });

        Assert.True(result.IsSuccess);
        Assert.Null(result.LinuxMetrics!.DiskList);
        Assert.Equal(DiskListStatus.Paused, result.LinuxMetrics.DiskListStatus);
        Assert.NotNull(result.LinuxMetrics.MemInfo);
        Assert.DoesNotContain(LinuxMetricsCommandCatalog.DiskList, harness.CommandTexts);
    }

    [Fact]
    public async Task A_paused_mac_list_runs_neither_df_nor_mount()
    {
        using var harness = new Harness([]);

        var result = await harness.CollectMacOsAsync(LongDeadline() with { DiskListPaused = true });

        Assert.True(result.IsSuccess);
        Assert.Equal(DiskListStatus.Paused, result.MacOsMetrics!.DiskListStatus);
        Assert.DoesNotContain(MacOsMetricsCommandCatalog.DiskList, harness.CommandTexts);
        Assert.DoesNotContain(MacOsMetricsCommandCatalog.MountList, harness.CommandTexts);
    }

    [Fact]
    public async Task Another_ssh_error_on_the_list_while_connected_costs_only_the_list()
    {
        using var harness = new Harness(new Dictionary<string, FakeCommand>
        {
            [LinuxMetricsCommandCatalog.DiskList] = new() { FailWith = new Renci.SshNet.Common.SshException("channel open failed") },
        });

        var result = await harness.CollectLinuxAsync(LongDeadline());

        Assert.True(result.IsSuccess);
        Assert.Null(result.LinuxMetrics!.DiskList);
        Assert.Equal(DiskListStatus.Failed, result.LinuxMetrics.DiskListStatus);
        Assert.NotNull(result.LinuxMetrics.MemInfo);
    }

    [Fact]
    public async Task Another_ssh_error_on_the_mac_list_while_connected_costs_only_the_list()
    {
        using var harness = new Harness(new Dictionary<string, FakeCommand>
        {
            [MacOsMetricsCommandCatalog.MountList] = new() { FailWith = new Renci.SshNet.Common.SshException("channel open failed") },
        });

        var result = await harness.CollectMacOsAsync(LongDeadline());

        Assert.True(result.IsSuccess);
        Assert.Null(result.MacOsMetrics!.DiskList);
        Assert.Equal(DiskListStatus.Failed, result.MacOsMetrics.DiskListStatus);
        Assert.NotNull(result.MacOsMetrics.CpuTop);
    }

    [Fact]
    public async Task An_ssh_error_on_the_list_after_the_connection_dropped_fails_the_collection_as_before()
    {
        using var harness = new Harness(
            new Dictionary<string, FakeCommand>
            {
                [LinuxMetricsCommandCatalog.DiskList] = new() { FailWith = new Renci.SshNet.Common.SshConnectionException("connection lost") },
            },
            isConnected: () => false);

        var result = await harness.CollectLinuxAsync(LongDeadline());

        Assert.False(result.IsSuccess);
        Assert.Null(result.LinuxMetrics);
    }

    [Fact]
    public async Task With_4_2_seconds_left_the_list_stops_half_a_second_before_the_deadline()
    {
        using var harness = new Harness(new Dictionary<string, FakeCommand>
        {
            [LinuxMetricsCommandCatalog.DiskList] = new() { NeverEnds = true },
        });
        var stopwatch = new Stopwatch();
        harness.Command(LinuxMetricsCommandCatalog.DiskList).Started += stopwatch.Start;

        // The commands before the list take a few milliseconds: about 4.2 s is left when the list starts.
        var result = await harness.CollectLinuxAsync(SshOperationDeadline.After(TimeProvider.System, TimeSpan.FromMilliseconds(4200)));

        Assert.True(result.IsSuccess);
        Assert.Equal(DiskListStatus.TimedOut, result.LinuxMetrics!.DiskListStatus);
        // The exact 3.7 s limit is DiskListLimitFor's own test (4200 -> 3700); here, only that the list stops in time
        // with room for a busy runner, before the 4.2 s deadline.
        Assert.InRange(stopwatch.Elapsed, TimeSpan.FromMilliseconds(3400), TimeSpan.FromMilliseconds(4100));
    }

    [Fact]
    public async Task After_a_4_second_list_a_due_probe_still_runs_with_its_full_timeout()
    {
        // Phase 2 runs on the reservation's own token, not the collection's budget: a list that used its whole 4 s
        // limit leaves less than the probe's timeout of the 5 s budget, and the probe still completes.
        using var harness = new Harness(new Dictionary<string, FakeCommand>
        {
            [LinuxMetricsCommandCatalog.DiskList] = new() { NeverEnds = true },
            [ProbeShellInvocation.CommandText] = new() { Output = "probe ran\n", Delay = TimeSpan.FromSeconds(1.5) },
        });
        var probe = new RecordingProbe();
        var reservation = new RemoteProbeScheduler([probe], new HistoryGeneration()).TryReserve(Guid.NewGuid(), CancellationToken.None);
        var budget = SshOperationDeadline.After(TimeProvider.System, TimeSpan.FromSeconds(5));

        var result = await harness.CollectLinuxAsync(budget, phases: new SshSessionPhases(_ => { }, reservation));

        Assert.True(result.IsSuccess);
        Assert.Equal(DiskListStatus.TimedOut, result.LinuxMetrics!.DiskListStatus);
        Assert.True(budget.Remaining < TimeSpan.Zero, $"left {budget.Remaining}");
        var outcome = Assert.Single(probe.Outcomes);
        Assert.Equal(RemoteProbeOutcomeKind.Completed, outcome.Kind);
        Assert.Equal("probe ran\n", outcome.StandardOutput);
    }

    [Fact]
    public async Task The_session_still_runs_phase_two_probes_after_a_stopped_list()
    {
        using var harness = new Harness(new Dictionary<string, FakeCommand>
        {
            [LinuxMetricsCommandCatalog.DiskList] = new() { NeverEnds = true },
            [ProbeShellInvocation.CommandText] = new() { Output = "probe ran\n" },
        });
        var probe = new RecordingProbe();
        var reservation = new RemoteProbeScheduler([probe], new HistoryGeneration()).TryReserve(Guid.NewGuid(), CancellationToken.None);
        SshSessionResult? published = null;

        var result = await harness.CollectLinuxAsync(
            ShortDeadline(),
            phases: new SshSessionPhases(base1 => published = base1, reservation));

        Assert.True(result.IsSuccess);
        Assert.Same(result, published);
        Assert.Null(result.LinuxMetrics!.DiskList);
        var outcome = Assert.Single(probe.Outcomes);
        Assert.Equal(RemoteProbeOutcomeKind.Completed, outcome.Kind);
        Assert.Equal("probe ran\n", outcome.StandardOutput);
    }

    [Theory]
    [InlineData(0, true, DiskListStatus.Complete)]
    [InlineData(1, true, DiskListStatus.Partial)]
    [InlineData(2, false, DiskListStatus.Failed)]
    [InlineData(124, false, DiskListStatus.TimedOut)]
    [InlineData(null, false, DiskListStatus.Failed)]
    public async Task The_list_keeps_its_rows_when_df_exits_0_or_1_only(int? exitStatus, bool kept, DiskListStatus status)
    {
        using var harness = new Harness(new Dictionary<string, FakeCommand>
        {
            [LinuxMetricsCommandCatalog.DiskList] = new() { Output = LinuxList, ExitStatus = exitStatus },
        });

        var result = await harness.CollectLinuxAsync(LongDeadline());

        Assert.Equal(kept ? LinuxList : null, result.LinuxMetrics!.DiskList);
        Assert.Equal(status, result.LinuxMetrics.DiskListStatus);
    }

    [Theory]
    [InlineData(0, 0, DiskListStatus.Complete)]
    [InlineData(1, 0, DiskListStatus.Partial)]
    [InlineData(2, 0, DiskListStatus.Failed)]
    [InlineData(0, 1, DiskListStatus.Failed)]
    public async Task The_mac_list_status_follows_df_and_mount(int dfExit, int mountExit, DiskListStatus status)
    {
        using var harness = new Harness(new Dictionary<string, FakeCommand>
        {
            [MacOsMetricsCommandCatalog.DiskList] = new() { Output = "x\n", ExitStatus = dfExit },
            [MacOsMetricsCommandCatalog.MountList] = new() { Output = "y\n", ExitStatus = mountExit },
        });

        var result = await harness.CollectMacOsAsync(LongDeadline());

        Assert.Equal(status, result.MacOsMetrics!.DiskListStatus);
        Assert.Equal(status is DiskListStatus.Complete or DiskListStatus.Partial ? "x\n" : null, result.MacOsMetrics.DiskList);
    }

    [Fact]
    public async Task Exit_status_1_still_fails_every_other_command()
    {
        using var harness = new Harness(new Dictionary<string, FakeCommand>
        {
            [LinuxMetricsCommandCatalog.RootFileSystem] = new() { Output = LinuxList, ExitStatus = 1 },
            [LinuxMetricsCommandCatalog.MemInfo] = new() { Output = "MemTotal: 1 kB\n", ExitStatus = 1 },
        });

        var result = await harness.CollectLinuxAsync(LongDeadline());

        Assert.Null(result.LinuxMetrics!.RootFileSystem);
        Assert.Null(result.LinuxMetrics.MemInfo);
    }

    [Fact]
    public async Task Too_little_budget_left_skips_the_list_without_running_it()
    {
        using var harness = new Harness([]);

        var result = await harness.CollectLinuxAsync(SshOperationDeadline.After(TimeProvider.System, TimeSpan.FromMilliseconds(600)));

        Assert.True(result.IsSuccess);
        Assert.Null(result.LinuxMetrics!.DiskList);
        Assert.Equal(DiskListStatus.Skipped, result.LinuxMetrics.DiskListStatus);
        Assert.DoesNotContain(LinuxMetricsCommandCatalog.DiskList, harness.CommandTexts);
    }

    [Fact]
    public async Task A_hung_mac_mount_costs_only_the_list_and_takes_df_with_it()
    {
        using var harness = new Harness(new Dictionary<string, FakeCommand>
        {
            [MacOsMetricsCommandCatalog.DiskList] = new() { Output = "Filesystem 1024-blocks Used Available Capacity Mounted on\n" },
            [MacOsMetricsCommandCatalog.MountList] = new() { NeverEnds = true },
        });
        var stopwatch = Stopwatch.StartNew();

        var result = await harness.CollectMacOsAsync(ShortDeadline());

        Assert.True(result.IsSuccess);
        var data = result.MacOsMetrics!;
        Assert.NotNull(data.CpuTop);
        Assert.NotNull(data.RootFileSystem);
        Assert.Null(data.DiskList);
        Assert.Null(data.MountList);
        await harness.Command(MacOsMetricsCommandCatalog.MountList).Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3), $"took {stopwatch.Elapsed}");
    }

    [Theory]
    [InlineData(MacOsMetricsCommandCatalog.DiskList)]
    [InlineData(MacOsMetricsCommandCatalog.MountList)]
    public async Task Mac_snapshot_does_not_wait_for_an_unresponsive_channel(string command)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var harness = new Harness(new Dictionary<string, FakeCommand>
        {
            [command] = new() { IgnoreCancellationUntil = release.Task },
        });
        try
        {
            var result = await harness.CollectMacOsAsync(ShortDeadline()).WaitAsync(TimeSpan.FromSeconds(3));

            Assert.Contains(command, harness.CommandTexts);
            Assert.True(result.IsSuccess);
            Assert.NotNull(result.MacOsMetrics!.CpuTop);
            Assert.NotNull(result.MacOsMetrics.PhysicalMemory);
            Assert.NotNull(result.MacOsMetrics.RootFileSystem);
            Assert.Null(result.MacOsMetrics.DiskList);
            Assert.Null(result.MacOsMetrics.MountList);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task A_hung_mac_df_never_runs_mount()
    {
        using var harness = new Harness(new Dictionary<string, FakeCommand>
        {
            [MacOsMetricsCommandCatalog.DiskList] = new() { NeverEnds = true },
        });

        var result = await harness.CollectMacOsAsync(ShortDeadline());

        Assert.True(result.IsSuccess);
        Assert.Null(result.MacOsMetrics!.DiskList);
        Assert.Null(result.MacOsMetrics.MountList);
        Assert.DoesNotContain(MacOsMetricsCommandCatalog.MountList, harness.CommandTexts);
        Assert.Equal(MacOsMetricsCommandCatalog.DiskList, harness.CommandTexts[^1]);
        Assert.All(harness.CommandTexts, text => Assert.Contains(text, MacOsMetricsCommandCatalog.All));
    }

    [Fact]
    public async Task A_mac_mount_that_fails_drops_the_list()
    {
        using var harness = new Harness(new Dictionary<string, FakeCommand>
        {
            [MacOsMetricsCommandCatalog.DiskList] = new() { Output = "x\n", ExitStatus = 1 },
            [MacOsMetricsCommandCatalog.MountList] = new() { Output = "y\n", ExitStatus = 1 },
        });

        var result = await harness.CollectMacOsAsync(LongDeadline());

        Assert.Null(result.MacOsMetrics!.DiskList);
        Assert.Null(result.MacOsMetrics.MountList);
    }

    [Theory]
    [InlineData(null, 4000.0)]
    [InlineData(10000.0, 4000.0)]
    [InlineData(4500.0, 4000.0)]
    [InlineData(4200.0, 3700.0)]
    [InlineData(2000.0, 1500.0)]
    [InlineData(750.0, 250.0)]
    [InlineData(700.0, null)]
    [InlineData(0.0, null)]
    [InlineData(-100.0, null)]
    public void The_list_limit_is_4_seconds_and_never_past_the_budget(double? remainingMs, double? expectedMs)
    {
        var limit = SshNetSession.DiskListLimitFor(remainingMs is { } ms ? TimeSpan.FromMilliseconds(ms) : null);

        Assert.Equal(expectedMs is { } expected ? TimeSpan.FromMilliseconds(expected) : null, limit);
    }

    private sealed class Harness : IDisposable
    {
        private readonly SshNetSession _session;
        private readonly Dictionary<string, FakeCommand> _commands;

        public Harness(Dictionary<string, FakeCommand> commands, Func<bool>? isConnected = null)
        {
            _commands = commands;
            var password = new PasswordAuthenticationMethod("tester", "not-a-real-password");
            var info = new ConnectionInfo("127.0.0.1", 22, "tester", password) { Timeout = TimeSpan.FromSeconds(30) };
            _session = new SshNetSession(
                info,
                password,
                authenticationResource: null,
                connectGate: null,
                connectClient: static (_, _) => Task.CompletedTask,
                createCommand: (_, text, _) =>
                {
                    lock (CommandTexts)
                    {
                        CommandTexts.Add(text);
                    }

                    return Command(text).Fresh();
                },
                isConnected: isConnected ?? (static () => true));
        }

        public List<string> CommandTexts { get; } = [];

        public FakeCommand Command(string text)
        {
            lock (_commands)
            {
                if (!_commands.TryGetValue(text, out var command))
                {
                    command = new FakeCommand { Output = "ok\n" };
                    _commands[text] = command;
                }

                return command;
            }
        }

        public Task<SshSessionResult> CollectLinuxAsync(
            SshOperationDeadline deadline,
            CancellationToken cancellationToken = default,
            SshSessionPhases? phases = null) =>
            _session.CollectLinuxMetricsAsync(_ => true, TimeSpan.Zero, phases, deadline, cancellationToken);

        public Task<SshSessionResult> CollectMacOsAsync(SshOperationDeadline deadline) =>
            _session.CollectMacOsMetricsAsync(_ => true, null, deadline, CancellationToken.None);

        public Task<SshSessionResult> CollectMacOsAsync(SshOperationDeadline deadline, CancellationToken cancellationToken) =>
            _session.CollectMacOsMetricsAsync(_ => true, null, deadline, cancellationToken);

        public void Dispose() => _session.Dispose();
    }

    /// <summary>One command's behaviour; the session gets a fresh copy per exec, which reports back here.</summary>
    private sealed class FakeCommand : IRemoteCommand
    {
        private FakeCommand? _template;

        public event Action? Started;

        public string Output { get; init; } = string.Empty;

        public bool NeverEnds { get; init; }

        public Exception? FailWith { get; init; }

        public TimeSpan Delay { get; init; }

        public int? ExitStatus { get; init; } = 0;

        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task? IgnoreCancellationUntil { get; init; }

        public Stream OutputStream => new MemoryStream(Encoding.UTF8.GetBytes(Output), writable: false);

        public Stream ExtendedOutputStream => new MemoryStream([], writable: false);

        public FakeCommand Fresh() => new()
        {
            IgnoreCancellationUntil = IgnoreCancellationUntil,
            Output = Output,
            NeverEnds = NeverEnds,
            FailWith = FailWith,
            Delay = Delay,
            ExitStatus = ExitStatus,
            _template = this,
        };

        public async Task ExecuteAsync(CancellationToken cancellationToken)
        {
            _template?.Started?.Invoke();
            if (FailWith is not null)
            {
                throw FailWith;
            }

            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, cancellationToken);
            }

            if (IgnoreCancellationUntil is { } blocked)
            {
                await blocked;
                return;
            }

            if (!NeverEnds)
            {
                return;
            }

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                _template?.Cancelled.TrySetResult();

                throw;
            }
        }

        public Stream CreateInputStream() => new MemoryStream();

        public void Dispose()
        {
        }
    }

    private sealed class RecordingProbe : IRemoteProbe
    {
        public List<RemoteProbeOutcome> Outcomes { get; } = [];

        public string Id => "disk-list-test";

        public ServerOperatingSystem OperatingSystem => ServerOperatingSystem.Linux;

        public string Command => "uptime";

        public int OutputLimitBytes => 1024;

        public TimeSpan Timeout => TimeSpan.FromSeconds(5);

        public TimeSpan MinimumInterval => TimeSpan.Zero;

        public void Accept(RemoteProbeOutcome outcome)
        {
            lock (Outcomes)
            {
                Outcomes.Add(outcome);
            }
        }
    }
}
