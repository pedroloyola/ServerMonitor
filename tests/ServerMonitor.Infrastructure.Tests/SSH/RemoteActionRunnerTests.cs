using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using ServerMonitor.Core.Domain;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Interfaces;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Probes;
using ServerMonitor.Core.Workloads;
using ServerMonitor.Infrastructure.SSH;

namespace ServerMonitor.Infrastructure.Tests.SSH;

/// <summary>
/// User-started remote actions: one exec of <c>sh -c '&lt;script&gt;'</c> with only the payload on standard input, run
/// only for a fresh, unspent gesture from a click, never from background work, one at a time per server.
/// </summary>
public sealed class RemoteActionRunnerTests
{
    private const string Script = "d=\"$HOME/.example\"; mkdir -p \"$d\" && cat > \"$d/file.new\" && echo done";
    private const string ActionId = "tool.install";

    private static readonly Guid LinuxServer = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherLinuxServer = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid MacServer = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid AutoServer = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid NoCredentialServer = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid UnknownOsServer = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid AutoMacServer = Guid.Parse("77777777-7777-7777-7777-777777777777");
    private static readonly Guid MissingServer = Guid.Parse("88888888-8888-8888-8888-888888888888");

    // ---- 1. The exec: the script as the command, only the payload on standard input. ----

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1000)]
    [InlineData(RemoteActionLimits.MaxPayloadBytes)]
    public async Task The_script_is_the_command_and_standard_input_is_exactly_the_payload(int size)
    {
        var payload = RandomNumberGenerator.GetBytes(size);
        var fixture = new Fixture(payload);

        var outcome = await fixture.RunAsync(LinuxServer);

        Assert.Equal(RemoteActionOutcomeKind.Completed, outcome.Kind);
        var call = Assert.Single(fixture.Transport.Calls);
        Assert.Equal(LinuxServer, call.Server.Id);
        Assert.Equal("sh -c '" + Script + "'", call.Exec.CommandText);
        Assert.Equal(SHA256.HashData(payload), SHA256.HashData(call.Exec.StandardInput));
        Assert.Equal(size, call.Exec.StandardInput.Length);
        Assert.Equal(1024, call.Exec.OutputLimitBytes);
        Assert.Equal(TimeSpan.FromSeconds(60), call.Exec.Timeout);
        Assert.Equal(RemoteActionRunner.ConnectionTimeout, call.ConnectionTimeout);
    }

    [Fact]
    public async Task Each_run_gets_its_own_copy_of_the_payload()
    {
        var fixture = new Fixture([1, 2, 3]);

        await fixture.RunAsync(LinuxServer);
        fixture.Transport.Calls[0].Exec.StandardInput[0] = 9;
        await fixture.RunAsync(LinuxServer);

        Assert.Equal(new byte[] { 1, 2, 3 }, fixture.Transport.Calls[1].Exec.StandardInput);
    }

    [Fact]
    public void The_command_is_only_ever_what_the_invocation_builds_for_a_valid_script()
    {
        Assert.True(RemoteActionInvocation.IsActionCommand("sh -c '" + Script + "'"));
        Assert.False(RemoteActionInvocation.IsActionCommand(null));
        Assert.False(RemoteActionInvocation.IsActionCommand("sh -c ''"));
        Assert.False(RemoteActionInvocation.IsActionCommand("sh -c 'echo a'; id'"));
        Assert.False(RemoteActionInvocation.IsActionCommand("sh -c 'echo \\'"));
        Assert.False(RemoteActionInvocation.IsActionCommand("sh -c 'echo a\r'"));
        Assert.False(RemoteActionInvocation.IsActionCommand("sh -c 'echo a\necho b'"));
        Assert.False(RemoteActionInvocation.IsActionCommand("sh -c 'echo a!'"));
        Assert.False(RemoteActionInvocation.IsActionCommand("sh  -c 'echo a'"));
        Assert.False(RemoteActionInvocation.IsActionCommand("bash -c 'echo a'"));
        Assert.False(RemoteActionInvocation.IsActionCommand("sh -c 'echo a"));
        Assert.False(RemoteActionInvocation.IsActionCommand(" sh -c 'echo a'"));
        Assert.False(RemoteActionInvocation.IsActionCommand(ProbeShellInvocation.CommandText));
        Assert.Throws<ArgumentException>(() => RemoteActionInvocation.CommandText("echo 'x'"));
    }

    // ---- 2. Refusals, in order, before any SSH work. ----

    [Fact]
    public async Task Background_work_is_refused_even_with_a_fresh_gesture()
    {
        var fixture = new Fixture();
        var gesture = fixture.Gestures.Issue(LinuxServer, ActionId);

        RemoteActionOutcome outcome;
        using (RemoteActionContext.EnterBackground())
        {
            outcome = await fixture.Runner.RunAsync(ActionId, LinuxServer, gesture, CancellationToken.None);
        }

        Assert.Equal(RemoteActionRefusal.BackgroundContext, outcome.Refusal);
        Assert.Empty(fixture.Transport.Calls);
    }

    [Fact]
    public async Task Work_started_from_background_work_is_still_background()
    {
        var fixture = new Fixture();
        var gesture = fixture.Gestures.Issue(LinuxServer, ActionId);

        Task<RemoteActionOutcome> started;
        using (RemoteActionContext.EnterBackground())
        {
            started = Task.Run(() => fixture.Runner.RunAsync(ActionId, LinuxServer, gesture, CancellationToken.None));
        }

        Assert.Equal(RemoteActionRefusal.BackgroundContext, (await started).Refusal);
        Assert.False(RemoteActionContext.IsBackground);
        Assert.Empty(fixture.Transport.Calls);
    }

    [Fact]
    public void A_gesture_cannot_be_issued_from_background_work()
    {
        var gestures = new RemoteActionGestures();

        using (RemoteActionContext.EnterBackground())
        {
            Assert.Throws<InvalidOperationException>(() => gestures.Issue(LinuxServer, ActionId));
        }

        Assert.NotNull(gestures.Issue(LinuxServer, ActionId));
    }

    [Fact]
    public async Task No_gesture_is_refused()
    {
        var fixture = new Fixture();

        var outcome = await fixture.Runner.RunAsync(ActionId, LinuxServer, null, CancellationToken.None);

        Assert.Equal(RemoteActionOutcomeKind.Refused, outcome.Kind);
        Assert.Equal(RemoteActionRefusal.NoGesture, outcome.Refusal);
        Assert.Empty(fixture.Transport.Calls);
    }

    [Fact]
    public async Task A_gesture_runs_once_only()
    {
        var fixture = new Fixture();
        var gesture = fixture.Gestures.Issue(LinuxServer, ActionId);

        var first = await fixture.Runner.RunAsync(ActionId, LinuxServer, gesture, CancellationToken.None);
        var second = await fixture.Runner.RunAsync(ActionId, LinuxServer, gesture, CancellationToken.None);

        Assert.Equal(RemoteActionOutcomeKind.Completed, first.Kind);
        Assert.Equal(RemoteActionRefusal.NoGesture, second.Refusal);
        Assert.Single(fixture.Transport.Calls);
    }

    [Fact]
    public async Task A_gesture_is_good_for_ten_seconds_and_not_one_tick_more()
    {
        var fixture = new Fixture();
        var atLimit = fixture.Gestures.Issue(LinuxServer, ActionId);
        var expired = fixture.Gestures.Issue(LinuxServer, ActionId);

        fixture.Time.Advance(RemoteActionGestures.Lifetime);
        var kept = await fixture.Runner.RunAsync(ActionId, LinuxServer, atLimit, CancellationToken.None);
        fixture.Time.Advance(TimeSpan.FromTicks(1));
        var refused = await fixture.Runner.RunAsync(ActionId, LinuxServer, expired, CancellationToken.None);

        Assert.Equal(RemoteActionOutcomeKind.Completed, kept.Kind);
        Assert.Equal(RemoteActionRefusal.NoGesture, refused.Refusal);
        Assert.Single(fixture.Transport.Calls);
    }

    [Fact]
    public void A_gesture_from_the_future_is_refused()
    {
        var clock = new SettableClock { Now = DateTimeOffset.Parse("2026-12-11T10:00:00Z") };
        var gestures = new RemoteActionGestures(clock);
        var gesture = gestures.Issue(LinuxServer, ActionId);
        clock.Now -= TimeSpan.FromSeconds(1);

        Assert.False(gestures.TrySpend(gesture, LinuxServer, ActionId));
    }

    [Fact]
    public async Task A_gesture_for_another_server_or_action_is_refused_and_spent()
    {
        var fixture = new Fixture();
        var forOtherServer = fixture.Gestures.Issue(OtherLinuxServer, ActionId);
        var forOtherAction = fixture.Gestures.Issue(LinuxServer, "tool.remove");

        var wrongServer = await fixture.Runner.RunAsync(ActionId, LinuxServer, forOtherServer, CancellationToken.None);
        var wrongAction = await fixture.Runner.RunAsync(ActionId, LinuxServer, forOtherAction, CancellationToken.None);
        var retryServer = await fixture.Runner.RunAsync(ActionId, OtherLinuxServer, forOtherServer, CancellationToken.None);
        var retryAction = await fixture.Runner.RunAsync("tool.remove", LinuxServer, forOtherAction, CancellationToken.None);

        Assert.Equal(RemoteActionRefusal.NoGesture, wrongServer.Refusal);
        Assert.Equal(RemoteActionRefusal.NoGesture, wrongAction.Refusal);
        Assert.Equal(RemoteActionRefusal.NoGesture, retryServer.Refusal);
        Assert.Equal(RemoteActionRefusal.NoGesture, retryAction.Refusal);
        Assert.Empty(fixture.Transport.Calls);
    }

    [Fact]
    public async Task A_gesture_from_another_issuer_is_refused()
    {
        var fixture = new Fixture();
        var foreign = new RemoteActionGestures().Issue(LinuxServer, ActionId);

        var outcome = await fixture.Runner.RunAsync(ActionId, LinuxServer, foreign, CancellationToken.None);

        Assert.Equal(RemoteActionRefusal.NoGesture, outcome.Refusal);
        Assert.Empty(fixture.Transport.Calls);
    }

    [Fact]
    public async Task An_unknown_action_is_refused_after_its_gesture_is_spent()
    {
        var fixture = new Fixture();
        var gesture = fixture.Gestures.Issue(LinuxServer, "tool.unknown");

        var first = await fixture.Runner.RunAsync("tool.unknown", LinuxServer, gesture, CancellationToken.None);
        var again = await fixture.Runner.RunAsync("tool.unknown", LinuxServer, gesture, CancellationToken.None);

        Assert.Equal(RemoteActionRefusal.UnknownAction, first.Refusal);
        Assert.Equal(RemoteActionRefusal.NoGesture, again.Refusal);
        Assert.Empty(fixture.Transport.Calls);
    }

    [Fact]
    public async Task The_source_build_registers_no_action_so_every_run_is_refused()
    {
        var gestures = new RemoteActionGestures();
        var transport = new RecordingTransport();
        var runner = new RemoteActionRunner(
            new RemoteActionRegistry([]), gestures, new FakeServers(Fixture.AllServers), new InMemoryWorkloads(), transport);

        var outcome = await runner.RunAsync(ActionId, LinuxServer, gestures.Issue(LinuxServer, ActionId), CancellationToken.None);

        Assert.Equal(RemoteActionRefusal.UnknownAction, outcome.Refusal);
        Assert.Empty(transport.Calls);
    }

    [Theory]
    [InlineData("88888888-8888-8888-8888-888888888888")]
    [InlineData("55555555-5555-5555-5555-555555555555")]
    [InlineData("66666666-6666-6666-6666-666666666666")]
    public async Task A_missing_unmonitored_or_credential_less_server_is_unavailable(string server)
    {
        var fixture = new Fixture();

        var outcome = await fixture.RunAsync(Guid.Parse(server));

        Assert.Equal(RemoteActionRefusal.ServerUnavailable, outcome.Refusal);
        Assert.Empty(fixture.Transport.Calls);
    }

    [Fact]
    public async Task A_server_of_another_operating_system_is_refused()
    {
        var fixture = new Fixture();

        var mac = await fixture.RunAsync(MacServer);
        var autoMac = await fixture.RunAsync(AutoMacServer);

        Assert.Equal(RemoteActionRefusal.WrongOperatingSystem, mac.Refusal);
        Assert.Equal(RemoteActionRefusal.WrongOperatingSystem, autoMac.Refusal);
        Assert.Empty(fixture.Transport.Calls);
    }

    [Fact]
    public async Task An_auto_server_without_a_service_list_is_refused_and_one_seen_as_Linux_runs()
    {
        var fixture = new Fixture();
        fixture.Workloads.Remove(AutoServer);

        var unknown = await fixture.RunAsync(AutoServer);
        fixture.Workloads.Set(Snapshot(AutoServer, ServiceManager.Systemd));
        var linux = await fixture.RunAsync(AutoServer);

        Assert.Equal(RemoteActionRefusal.WrongOperatingSystem, unknown.Refusal);
        Assert.Equal(RemoteActionOutcomeKind.Completed, linux.Kind);
    }

    [Fact]
    public async Task One_action_at_a_time_per_server()
    {
        var fixture = new Fixture();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Transport.Hold = release.Task;

        var first = fixture.RunAsync(LinuxServer);
        await fixture.Transport.Started.Task;
        fixture.Transport.Hold = null;
        var busy = await fixture.RunAsync(LinuxServer);
        var otherServer = await fixture.RunAsync(OtherLinuxServer);
        release.SetResult();
        var done = await first;
        var after = await fixture.RunAsync(LinuxServer);

        Assert.Equal(RemoteActionRefusal.Busy, busy.Refusal);
        Assert.Equal(RemoteActionOutcomeKind.Completed, otherServer.Kind);
        Assert.Equal(RemoteActionOutcomeKind.Completed, done.Kind);
        Assert.Equal(RemoteActionOutcomeKind.Completed, after.Kind);
        Assert.Equal(3, fixture.Transport.Calls.Count);
    }

    [Fact]
    public async Task A_transport_that_throws_frees_the_server()
    {
        var fixture = new Fixture();
        fixture.Transport.Throw = new IOException("boom");

        var failed = await fixture.RunAsync(LinuxServer);
        fixture.Transport.Throw = null;
        var after = await fixture.RunAsync(LinuxServer);

        Assert.Equal(RemoteActionOutcomeKind.Failed, failed.Kind);
        Assert.Null(failed.ConnectionError);
        Assert.Equal(RemoteActionOutcomeKind.Completed, after.Kind);
    }

    [Fact]
    public async Task Cancellation_propagates_and_frees_the_server()
    {
        var fixture = new Fixture();
        using var cts = new CancellationTokenSource();
        fixture.Transport.Hold = new TaskCompletionSource().Task;

        var running = fixture.Runner.RunAsync(ActionId, LinuxServer, fixture.Gestures.Issue(LinuxServer, ActionId), cts.Token);
        await fixture.Transport.Started.Task;
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        fixture.Transport.Hold = null;

        Assert.Equal(RemoteActionOutcomeKind.Completed, (await fixture.RunAsync(LinuxServer)).Kind);
    }

    // ---- 3. Results. ----

    [Theory]
    [InlineData(SshConnectionErrorCode.HostKeyUnknown)]
    [InlineData(SshConnectionErrorCode.HostKeyMismatch)]
    [InlineData(SshConnectionErrorCode.JumpHostKeyUnknown)]
    [InlineData(SshConnectionErrorCode.AuthenticationFailed)]
    public async Task A_connection_error_is_passed_through_with_nothing_run(SshConnectionErrorCode error)
    {
        var fixture = new Fixture();
        fixture.Transport.Result = new RemoteReadTransportResult(error, null);

        var outcome = await fixture.RunAsync(LinuxServer);

        Assert.Equal(RemoteActionOutcomeKind.Failed, outcome.Kind);
        Assert.Equal(error, outcome.ConnectionError);
        Assert.Null(outcome.StandardOutput);
        Assert.Null(outcome.ExitStatus);
    }

    [Fact]
    public async Task A_completed_run_keeps_its_exit_status_and_output()
    {
        var fixture = new Fixture();
        fixture.Transport.Result = new(SshConnectionErrorCode.None, new RemoteReadExecution(true, 3, "done\n", false, false));

        var outcome = await fixture.RunAsync(LinuxServer);

        Assert.Equal(RemoteActionOutcomeKind.Completed, outcome.Kind);
        Assert.Equal(3, outcome.ExitStatus);
        Assert.Equal("done\n", outcome.StandardOutput);
        Assert.Null(outcome.Refusal);
    }

    [Fact]
    public async Task A_timed_out_run_is_reported_without_output()
    {
        var fixture = new Fixture();
        fixture.Transport.Result = new(SshConnectionErrorCode.None, new RemoteReadExecution(true, null, "partial", false, true));

        var outcome = await fixture.RunAsync(LinuxServer);

        Assert.Equal(RemoteActionOutcomeKind.TimedOut, outcome.Kind);
        Assert.Null(outcome.StandardOutput);
    }

    [Fact]
    public async Task Output_over_the_limit_is_dropped_whatever_the_transport_says()
    {
        var fixture = new Fixture();
        fixture.Transport.Result = new(SshConnectionErrorCode.None, new RemoteReadExecution(true, 0, "x", true, false));
        var flagged = await fixture.RunAsync(LinuxServer);
        fixture.Transport.Result = new(SshConnectionErrorCode.None, new RemoteReadExecution(true, 0, new string('\u00e9', 513), false, false));
        var counted = await fixture.RunAsync(LinuxServer);
        fixture.Transport.Result = new(SshConnectionErrorCode.None, new RemoteReadExecution(true, 0, new string('\u00e9', 512), false, false));
        var atLimit = await fixture.RunAsync(LinuxServer);

        Assert.Equal(RemoteActionOutcomeKind.OutputExceededLimit, flagged.Kind);
        Assert.Null(flagged.StandardOutput);
        Assert.Equal(RemoteActionOutcomeKind.OutputExceededLimit, counted.Kind);
        Assert.Null(counted.StandardOutput);
        Assert.Equal(RemoteActionOutcomeKind.Completed, atLimit.Kind);
    }

    [Fact]
    public async Task A_command_that_did_not_run_fails()
    {
        var fixture = new Fixture();
        fixture.Transport.Result = new(SshConnectionErrorCode.None, new RemoteReadExecution(false, null, null, false, false));

        Assert.Equal(RemoteActionOutcomeKind.Failed, (await fixture.RunAsync(LinuxServer)).Kind);
    }

    [Fact]
    public async Task ToString_never_carries_the_output()
    {
        var fixture = new Fixture();
        fixture.Transport.Result = new(SshConnectionErrorCode.None, new RemoteReadExecution(true, 0, "SECRET-OUTPUT", false, false));

        var outcome = await fixture.RunAsync(LinuxServer);

        Assert.Equal("SECRET-OUTPUT", outcome.StandardOutput);
        Assert.DoesNotContain("SECRET-OUTPUT", outcome.ToString());
    }

    private static ServerWorkloadSnapshot Snapshot(Guid serverId, ServiceManager manager) => new()
    {
        ServerId = serverId,
        CapturedAtUtc = DateTimeOffset.UnixEpoch,
        Docker = new DockerSnapshot { Availability = DockerAvailability.Available, Containers = [] },
        Services = new ServiceSnapshot
        {
            Manager = manager,
            Availability = WorkloadServiceAvailability.Available,
            Services = [],
        },
    };

    private sealed class Fixture
    {
        public static readonly IReadOnlyList<Server> AllServers =
        [
            Server(LinuxServer, ServerOperatingSystem.Linux),
            Server(OtherLinuxServer, ServerOperatingSystem.Linux),
            Server(MacServer, ServerOperatingSystem.MacOS),
            Server(AutoServer, ServerOperatingSystem.Auto) with
            {
                AuthenticationMethod = AuthenticationMethod.SshKey,
                PrivateKeyPath = "C:\\keys\\id_ed25519",
                CredentialReferenceId = null,
            },
            Server(AutoMacServer, ServerOperatingSystem.Auto),
            Server(NoCredentialServer, ServerOperatingSystem.Linux) with { CredentialReferenceId = null },
            Server(UnknownOsServer, ServerOperatingSystem.Unknown),
        ];

        public Fixture(byte[]? payload = null)
        {
            Workloads.Set(Snapshot(AutoServer, ServiceManager.Systemd));
            Workloads.Set(Snapshot(AutoMacServer, ServiceManager.Launchd));

            var registry = new RemoteActionRegistry(
            [
                new Action(ActionId, payload ?? "payload"u8.ToArray()),
                new Action("tool.remove", []),
            ]);
            Assert.Equal(2, registry.Count);

            Gestures = new RemoteActionGestures(Time);
            Runner = new RemoteActionRunner(registry, Gestures, new FakeServers(AllServers), Workloads, Transport);
        }

        public FakeTimeProvider Time { get; } = new(DateTimeOffset.Parse("2026-12-11T10:00:00Z"));

        public RemoteActionGestures Gestures { get; }

        public InMemoryWorkloads Workloads { get; } = new();

        public RecordingTransport Transport { get; } = new();

        public RemoteActionRunner Runner { get; }

        /// <summary>Runs <see cref="ActionId"/> with a fresh gesture, as a click would.</summary>
        public Task<RemoteActionOutcome> RunAsync(Guid serverId) =>
            Runner.RunAsync(ActionId, serverId, Gestures.Issue(serverId, ActionId), CancellationToken.None);

        private static Server Server(Guid id, ServerOperatingSystem operatingSystem) => new()
        {
            Id = id,
            Name = "server",
            Host = "server.example",
            Username = "tester",
            OperatingSystem = operatingSystem,
            AuthenticationMethod = AuthenticationMethod.Password,
            CredentialReferenceId = Guid.Parse("99999999-9999-9999-9999-999999999999"),
        };
    }

    private sealed class SettableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Action(string id, byte[] payload) : IRemoteAction
    {
        public string Id => id;

        public ServerOperatingSystem OperatingSystem => ServerOperatingSystem.Linux;

        public string Command => Script;

        public ReadOnlyMemory<byte> Payload => payload;

        public int OutputLimitBytes => 1024;

        public TimeSpan Timeout => TimeSpan.FromSeconds(60);
    }

    private sealed class RecordingTransport : IRemoteReadTransport
    {
        public List<(Server Server, RemoteReadExec Exec, TimeSpan ConnectionTimeout)> Calls { get; } = [];

        public RemoteReadTransportResult Result { get; set; } =
            new(SshConnectionErrorCode.None, new RemoteReadExecution(true, 0, "done\n", false, false));

        public Task? Hold { get; set; }

        public Exception? Throw { get; set; }

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<RemoteReadTransportResult> ExecuteAsync(
            Server server,
            RemoteReadExec exec,
            TimeSpan connectionTimeout,
            CancellationToken cancellationToken)
        {
            Calls.Add((server, exec, connectionTimeout));
            var hold = Hold;
            Started.TrySetResult();
            if (Throw is not null)
            {
                throw Throw;
            }

            if (hold is not null)
            {
                await hold.WaitAsync(cancellationToken);
            }

            return Result;
        }
    }

    private sealed class InMemoryWorkloads : IServerWorkloadStore
    {
        private readonly Dictionary<Guid, ServerWorkloadSnapshot> _snapshots = [];

        public event EventHandler<Guid>? WorkloadChanged
        {
            add { }
            remove { }
        }

        public ServerWorkloadSnapshot? Get(Guid serverId) => _snapshots.GetValueOrDefault(serverId);

        public IReadOnlyCollection<ServerWorkloadSnapshot> GetAll() => _snapshots.Values;

        public void Set(ServerWorkloadSnapshot snapshot) => _snapshots[snapshot.ServerId] = snapshot;

        public void Remove(Guid serverId) => _snapshots.Remove(serverId);
    }

    private sealed class FakeServers(IReadOnlyList<Server> servers) : IServerService
    {
        public event EventHandler? ServersChanged
        {
            add { }
            remove { }
        }

        public Task<IReadOnlyList<Server>> GetAllAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(servers);

        public Task<ServerOperationResult> AddAsync(ServerInput input, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ServerOperationResult> AddAsync(Guid id, ServerInput input, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ServerOperationResult> UpdateAsync(Guid id, ServerInput input, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> RemoveAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> HideAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> RestoreAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
