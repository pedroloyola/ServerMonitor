using System.Text;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Interfaces;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Probes;
using ServerMonitor.Core.Workloads;

namespace ServerMonitor.Infrastructure.SSH;

/// <summary>
/// Runs a registered action once, for one user gesture, in its own SSH session. Before any SSH work it checks, in this
/// order, and refuses on the first that fails:
/// <list type="number">
/// <item>it is not called from background work (<see cref="RemoteActionRefusal.BackgroundContext"/>);</item>
/// <item>the gesture was issued by this build's <see cref="RemoteActionGestures"/> for this server and action, is fresh
/// and unspent, and is spent now (<see cref="RemoteActionRefusal.NoGesture"/>);</item>
/// <item>the action id is registered (<see cref="RemoteActionRefusal.UnknownAction"/>);</item>
/// <item>the server exists, is monitored and has a credential (<see cref="RemoteActionRefusal.ServerUnavailable"/>), and
/// its operating system is the action's (<see cref="RemoteActionRefusal.WrongOperatingSystem"/>);</item>
/// <item>no other action is running on that server (<see cref="RemoteActionRefusal.Busy"/>).</item>
/// </list>
/// The session takes the same path as monitoring: the host key must already be trusted and match, or the connection
/// fails with no command run; there is no trust-on-first-use here. Nothing here logs the script, the payload or the
/// output.
/// </summary>
public sealed class RemoteActionRunner : IRemoteActionRunner
{
    /// <summary>The time allowed to connect, on top of the action's own timeout.</summary>
    public static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(15);

    private static readonly UTF8Encoding Utf8 = new(false, false);

    private readonly RemoteActionRegistry _registry;
    private readonly RemoteActionGestures _gestures;
    private readonly IServerService _servers;
    private readonly IServerWorkloadStore _workloads;
    private readonly IRemoteReadTransport _transport;
    private readonly object _gate = new();
    private readonly HashSet<Guid> _busy = [];

    public RemoteActionRunner(
        RemoteActionRegistry registry,
        RemoteActionGestures gestures,
        IServerService servers,
        IServerWorkloadStore workloads,
        SshConnectionService ssh)
        : this(registry, gestures, servers, workloads, (IRemoteReadTransport)(ssh ?? throw new ArgumentNullException(nameof(ssh))))
    {
    }

    internal RemoteActionRunner(
        RemoteActionRegistry registry,
        RemoteActionGestures gestures,
        IServerService servers,
        IServerWorkloadStore workloads,
        IRemoteReadTransport transport)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _gestures = gestures ?? throw new ArgumentNullException(nameof(gestures));
        _servers = servers ?? throw new ArgumentNullException(nameof(servers));
        _workloads = workloads ?? throw new ArgumentNullException(nameof(workloads));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
    }

    public async Task<RemoteActionOutcome> RunAsync(
        string actionId,
        Guid serverId,
        RemoteActionGesture? gesture,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (RemoteActionContext.IsBackground)
        {
            return RemoteActionOutcome.Refused(RemoteActionRefusal.BackgroundContext);
        }

        // Spent before anything else, so a gesture never outlives one attempt, whatever the attempt's fate.
        if (!_gestures.TrySpend(gesture, serverId, actionId))
        {
            return RemoteActionOutcome.Refused(RemoteActionRefusal.NoGesture);
        }

        if (!_registry.TryGet(actionId, out var action))
        {
            return RemoteActionOutcome.Refused(RemoteActionRefusal.UnknownAction);
        }

        var servers = await _servers.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var server = servers.FirstOrDefault(candidate => candidate.Id == serverId);
        if (server is null || !IsMonitored(server) || !HasCredential(server))
        {
            return RemoteActionOutcome.Refused(RemoteActionRefusal.ServerUnavailable);
        }

        if (OperatingSystemOf(server, _workloads.Get(serverId)) != action.OperatingSystem)
        {
            return RemoteActionOutcome.Refused(RemoteActionRefusal.WrongOperatingSystem);
        }

        lock (_gate)
        {
            if (!_busy.Add(serverId))
            {
                return RemoteActionOutcome.Refused(RemoteActionRefusal.Busy);
            }
        }

        try
        {
            RemoteReadTransportResult result;
            try
            {
                result = await _transport
                    .ExecuteAsync(server, RemoteActionInvocation.Build(action), ConnectionTimeout, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                return new RemoteActionOutcome(RemoteActionOutcomeKind.Failed, null, null, null, null);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return Classify(result, action);
        }
        finally
        {
            lock (_gate)
            {
                _busy.Remove(serverId);
            }
        }
    }

    private static RemoteActionOutcome Classify(RemoteReadTransportResult result, RemoteActionRegistration action)
    {
        var execution = result.Execution;
        if (execution is { TimedOut: true })
        {
            return new RemoteActionOutcome(RemoteActionOutcomeKind.TimedOut, null, null, null, null);
        }

        if (result.ErrorCode != SshConnectionErrorCode.None || execution is null)
        {
            return new RemoteActionOutcome(
                RemoteActionOutcomeKind.Failed,
                null,
                result.ErrorCode == SshConnectionErrorCode.None ? null : result.ErrorCode,
                null,
                null);
        }

        if (execution.OutputExceededLimit)
        {
            return new RemoteActionOutcome(RemoteActionOutcomeKind.OutputExceededLimit, null, null, execution.ExitStatus, null);
        }

        if (!execution.WasExecuted || execution.StandardOutput is null)
        {
            return new RemoteActionOutcome(RemoteActionOutcomeKind.Failed, null, null, null, null);
        }

        // The SSH layer bounds the read already; this keeps the limit true for any transport.
        return Utf8.GetByteCount(execution.StandardOutput) > action.OutputLimitBytes
            ? new RemoteActionOutcome(RemoteActionOutcomeKind.OutputExceededLimit, null, null, execution.ExitStatus, null)
            : new RemoteActionOutcome(RemoteActionOutcomeKind.Completed, null, null, execution.ExitStatus, execution.StandardOutput);
    }

    // The same set the monitoring engine polls.
    private static bool IsMonitored(Server server) =>
        server.OperatingSystem is ServerOperatingSystem.Auto or ServerOperatingSystem.Linux or ServerOperatingSystem.MacOS;

    private static bool HasCredential(Server server) => server.AuthenticationMethod switch
    {
        AuthenticationMethod.Password => server.CredentialReferenceId is { } reference && reference != Guid.Empty,
        AuthenticationMethod.SshKey => !string.IsNullOrWhiteSpace(server.PrivateKeyPath),
        _ => false,
    };

    // A configured OS wins; an Auto server takes the OS its latest service list was collected from.
    private static ServerOperatingSystem OperatingSystemOf(Server server, ServerWorkloadSnapshot? snapshot) =>
        server.OperatingSystem switch
        {
            ServerOperatingSystem.Linux or ServerOperatingSystem.MacOS => server.OperatingSystem,
            _ => snapshot?.Services.Manager switch
            {
                ServiceManager.Systemd => ServerOperatingSystem.Linux,
                ServiceManager.Launchd => ServerOperatingSystem.MacOS,
                _ => ServerOperatingSystem.Unknown,
            },
        };
}
