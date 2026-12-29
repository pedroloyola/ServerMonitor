using System.Text;
using Renci.SshNet;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Probes;
using ServerMonitor.Infrastructure.Collectors;
using ServerMonitor.Infrastructure.Collectors.Docker;
using ServerMonitor.Infrastructure.Collectors.Launchd;
using ServerMonitor.Infrastructure.Collectors.Linux;
using ServerMonitor.Infrastructure.Collectors.MacOS;
using ServerMonitor.Infrastructure.Collectors.Systemd;
using ServerMonitor.Infrastructure.Collectors.Workloads;

namespace ServerMonitor.Infrastructure.SSH;

internal sealed class SshNetSession(
    ConnectionInfo connectionInfo,
    Renci.SshNet.AuthenticationMethod authentication,
    IDisposable? authenticationResource,
    ISshConnectGate? connectGate = null,
    SshNetSession.ClientConnector? connectClient = null,
    SshNetSession.CommandFactory? createCommand = null,
    Func<bool>? isConnected = null) : ISshSession
{
    /// <summary>
    /// Test seam for the one SSH connect (TCP + key exchange + user authentication). Production always uses
    /// <see cref="SshClient.ConnectAsync"/>; a test substitutes it to prove when a session counts as authenticated.
    /// </summary>
    internal delegate Task ClientConnector(SshClient client, CancellationToken cancellationToken);

    /// <summary>
    /// Test seam for a command run with standard input (probes and reads). Production always uses
    /// <see cref="SshNetRemoteCommand.Create"/>; a test substitutes it to drive the exec without a server.
    /// </summary>
    internal delegate IRemoteCommand CommandFactory(SshClient client, string commandText, TimeSpan commandTimeout);

    private const int DefaultOutputLimit = 256 * 1024;
    private const int SmallOutputLimit = 16 * 1024;
    private const int ErrorOutputLimit = 16 * 1024;

    // df exits 1 when one file system could not be read but still prints the others (SVA-71); timeout exits 124.
    private const int DiskListPartialExitStatus = 1;
    private const int DiskListTimedOutExitStatus = 124;

    internal static readonly TimeSpan DiskListLimit = TimeSpan.FromSeconds(4);
    internal static readonly TimeSpan DiskListMargin = TimeSpan.FromMilliseconds(500);
    internal static readonly TimeSpan DiskListMinimum = TimeSpan.FromMilliseconds(250);

    // Workload inventories (docker ps, systemctl, launchctl print) can be larger than a metric source.
    private const int WorkloadListOutputLimit = 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly SshClient _client = new(connectionInfo);
    private readonly ClientConnector _connect = connectClient ?? (static (client, token) => client.ConnectAsync(token));
    private readonly CommandFactory _createCommand = createCommand ?? SshNetRemoteCommand.Create;

    // Test seam for whether the session is still up after an SSH error on the disk list; production asks the client.
    private readonly Func<bool>? _isConnected = isConnected;
    private bool _disposed;

    public Task<SshSessionResult> ConnectAsync(
        Func<HostKeyIdentity, bool> hostKeyVerifier,
        CancellationToken cancellationToken) =>
        RunAsync(SessionOperation.Connect, hostKeyVerifier, TimeSpan.Zero, default, cancellationToken);

    public Task<SshSessionResult> DetectOperatingSystemAsync(
        Func<HostKeyIdentity, bool> hostKeyVerifier,
        CancellationToken cancellationToken) =>
        RunAsync(SessionOperation.DetectOperatingSystem, hostKeyVerifier, TimeSpan.Zero, default, cancellationToken);

    public Task<SshSessionResult> CollectLinuxMetricsAsync(
        Func<HostKeyIdentity, bool> hostKeyVerifier,
        TimeSpan cpuSampleInterval,
        CancellationToken cancellationToken) =>
        RunAsync(SessionOperation.CollectLinuxMetrics, hostKeyVerifier, cpuSampleInterval, default, cancellationToken);

    public Task<SshSessionResult> CollectMacOsMetricsAsync(
        Func<HostKeyIdentity, bool> hostKeyVerifier,
        CancellationToken cancellationToken) =>
        RunAsync(SessionOperation.CollectMacOsMetrics, hostKeyVerifier, TimeSpan.Zero, default, cancellationToken);

    public Task<SshSessionResult> CollectLinuxMetricsAsync(
        Func<HostKeyIdentity, bool> hostKeyVerifier,
        TimeSpan cpuSampleInterval,
        SshSessionPhases phases,
        CancellationToken cancellationToken) =>
        RunAsync(SessionOperation.CollectLinuxMetrics, hostKeyVerifier, cpuSampleInterval, default, cancellationToken, phases);

    public Task<SshSessionResult> CollectMacOsMetricsAsync(
        Func<HostKeyIdentity, bool> hostKeyVerifier,
        SshSessionPhases phases,
        CancellationToken cancellationToken) =>
        RunAsync(SessionOperation.CollectMacOsMetrics, hostKeyVerifier, TimeSpan.Zero, default, cancellationToken, phases);

    public Task<SshSessionResult> CollectLinuxMetricsAsync(
        Func<HostKeyIdentity, bool> hostKeyVerifier,
        TimeSpan cpuSampleInterval,
        SshSessionPhases? phases,
        SshOperationDeadline deadline,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deadline);
        return RunAsync(
            SessionOperation.CollectLinuxMetrics,
            hostKeyVerifier,
            cpuSampleInterval,
            default,
            cancellationToken,
            phases,
            deadline: deadline);
    }

    public Task<SshSessionResult> CollectMacOsMetricsAsync(
        Func<HostKeyIdentity, bool> hostKeyVerifier,
        SshSessionPhases? phases,
        SshOperationDeadline deadline,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deadline);
        return RunAsync(
            SessionOperation.CollectMacOsMetrics,
            hostKeyVerifier,
            TimeSpan.Zero,
            default,
            cancellationToken,
            phases,
            deadline: deadline);
    }

    public Task<SshSessionResult> CollectWorkloadsAsync(
        Func<HostKeyIdentity, bool> hostKeyVerifier,
        WorkloadCollectionPlan plan,
        CancellationToken cancellationToken) =>
        RunAsync(SessionOperation.CollectWorkloads, hostKeyVerifier, TimeSpan.Zero, plan, cancellationToken);

    public Task<SshSessionResult> RunReadAsync(
        Func<HostKeyIdentity, bool> hostKeyVerifier,
        RemoteReadExec read,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);
        return RunAsync(SessionOperation.RunRead, hostKeyVerifier, TimeSpan.Zero, default, cancellationToken, read: read);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _client.Dispose();
        authentication.Dispose();
        authenticationResource?.Dispose();
        _disposed = true;
    }

    private async Task<SshSessionResult> RunAsync(
        SessionOperation operation,
        Func<HostKeyIdentity, bool> hostKeyVerifier,
        TimeSpan cpuSampleInterval,
        WorkloadCollectionPlan workloadPlan,
        CancellationToken cancellationToken,
        SshSessionPhases? phases = null,
        RemoteReadExec? read = null,
        SshOperationDeadline? deadline = null)
    {
        ArgumentNullException.ThrowIfNull(hostKeyVerifier);
        ObjectDisposedException.ThrowIf(_disposed, this);

        HostKeyIdentity? presentedHostKey = null;
        var hostKeyWasRejected = false;
        var authenticated = false;

        void OnHostKeyReceived(object? sender, Renci.SshNet.Common.HostKeyEventArgs args)
        {
            args.CanTrust = false;
            try
            {
                presentedHostKey = HostKeyIdentity.Create(
                    args.HostKeyName,
                    $"SHA256:{args.FingerPrintSHA256}");
                args.CanTrust = hostKeyVerifier(presentedHostKey);
                hostKeyWasRejected = !args.CanTrust;
            }
            catch
            {
                args.CanTrust = false;
                hostKeyWasRejected = true;
            }
        }

        _client.HostKeyReceived += OnHostKeyReceived;
        try
        {
            // The gate (jump tunnel only) admits exactly the one loopback connection this connect opens.
            connectGate?.BeforeConnect();
            try
            {
                await _connect(_client, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                connectGate?.AfterConnect();
            }

            // SshClient.ConnectAsync returns only after the server accepted the credential.
            authenticated = true;

            var detectedOperatingSystem = ServerOperatingSystem.Unknown;
            LinuxMetricsRawData? linuxMetrics = null;
            MacOsMetricsRawData? macOsMetrics = null;
            WorkloadRawData? workloads = null;
            RemoteReadExecution? remoteRead = null;
            if (operation == SessionOperation.DetectOperatingSystem)
            {
                var uname = await TryExecuteCommandAsync(
                        "uname -s",
                        SmallOutputLimit,
                        cancellationToken)
                    .ConfigureAwait(false);
                detectedOperatingSystem = SshOperatingSystemParser.ParseUname(uname);
            }
            else if (operation == SessionOperation.CollectLinuxMetrics)
            {
                linuxMetrics = await CollectLinuxDataAsync(cpuSampleInterval, deadline, cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (operation == SessionOperation.CollectMacOsMetrics)
            {
                macOsMetrics = await CollectMacOsDataAsync(deadline, cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (operation == SessionOperation.CollectWorkloads)
            {
                (workloads, detectedOperatingSystem) = await CollectWorkloadsDataAsync(
                        workloadPlan,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (operation == SessionOperation.RunRead)
            {
                remoteRead = await ExecuteReadAsync(read!, cancellationToken).ConfigureAwait(false);
            }

            var result = new SshSessionResult
            {
                ErrorCode = SshConnectionErrorCode.None,
                PresentedHostKey = presentedHostKey,
                DetectedOperatingSystem = detectedOperatingSystem,
                LinuxMetrics = linuxMetrics,
                MacOsMetrics = macOsMetrics,
                Workloads = workloads,
                RemoteRead = remoteRead,
                IdentificationReceived = true,
                AuthenticationCompleted = true,
                ConnectionEstablished = true
            };

            if (phases is not null && SshSessionPhases.IsPublishable(result))
            {
                // Phase 1 is published from here, while this session stays open for phase 2. The probes run on
                // the reservation's own token; the batch never throws, so phase 2 cannot turn this into a failure.
                RemoteResultCallback.Invoke(phases.OnBaseResult, result);
                var batch = phases.Probes?.Begin(operation == SessionOperation.CollectLinuxMetrics
                    ? ServerOperatingSystem.Linux
                    : ServerOperatingSystem.MacOS);
                if (batch is not null)
                {
                    await batch.RunAsync(ExecuteProbeAsync).ConfigureAwait(false);
                }
            }

            return result;
        }
        catch (Exception exception)
        {
            // Structural, not textual (M14.4b-2 §3): set only once the peer's version line arrived.
            var identificationReceived = !string.IsNullOrEmpty(connectionInfo.ServerVersion);
            return new SshSessionResult
            {
                ErrorCode = hostKeyWasRejected
                    ? SshConnectionErrorCode.HostKeyMismatch
                    : SshExceptionMapper.Map(exception, identificationReceived),
                PresentedHostKey = presentedHostKey,
                ExceptionType = exception.GetType().Name,
                HostKeyRejected = hostKeyWasRejected,
                IdentificationReceived = identificationReceived,
                AuthenticationCompleted = authenticated,
                ConnectionEstablished = identificationReceived
                                        || presentedHostKey is not null
                                        || SshExceptionMapper.ProvesEstablishedConnection(exception)
            };
        }
        finally
        {
            _client.HostKeyReceived -= OnHostKeyReceived;
            if (_client.IsConnected)
            {
                try
                {
                    _client.Disconnect();
                }
                catch
                {
                    // A best-effort disconnect must not replace the operation result.
                }
            }
        }
    }

    private async Task<LinuxMetricsRawData> CollectLinuxDataAsync(
        TimeSpan cpuSampleInterval,
        SshOperationDeadline? deadline,
        CancellationToken cancellationToken)
    {
        var firstCpuStat = await TryExecuteCommandAsync(
                LinuxMetricsCommandCatalog.CpuStat,
                DefaultOutputLimit,
                cancellationToken)
            .ConfigureAwait(false);

        await Task.Delay(cpuSampleInterval, cancellationToken).ConfigureAwait(false);

        var secondCpuStat = await TryExecuteCommandAsync(
                LinuxMetricsCommandCatalog.CpuStat,
                DefaultOutputLimit,
                cancellationToken)
            .ConfigureAwait(false);
        var memInfo = await TryExecuteCommandAsync(
                LinuxMetricsCommandCatalog.MemInfo,
                DefaultOutputLimit,
                cancellationToken)
            .ConfigureAwait(false);
        var rootFileSystem = await TryExecuteCommandAsync(
                LinuxMetricsCommandCatalog.RootFileSystem,
                DefaultOutputLimit,
                cancellationToken)
            .ConfigureAwait(false);
        var uptime = await TryExecuteCommandAsync(
                LinuxMetricsCommandCatalog.Uptime,
                SmallOutputLimit,
                cancellationToken)
            .ConfigureAwait(false);
        var hostname = await TryExecuteCommandAsync(
                LinuxMetricsCommandCatalog.Hostname,
                SmallOutputLimit,
                cancellationToken)
            .ConfigureAwait(false);
        var osRelease = await TryExecuteCommandAsync(
                LinuxMetricsCommandCatalog.OsRelease,
                DefaultOutputLimit,
                cancellationToken)
            .ConfigureAwait(false);
        var loadAverage = await TryExecuteCommandAsync(
                LinuxMetricsCommandCatalog.LoadAverage,
                SmallOutputLimit,
                cancellationToken)
            .ConfigureAwait(false);

        // Last, so nothing above waits on it; see RunDiskListAsync.
        var diskList = await RunDiskListAsync(
                deadline,
                async token =>
                {
                    var df = await ExecuteCatalogCommandAsync(
                            LinuxMetricsCommandCatalog.DiskList,
                            DefaultOutputLimit,
                            token)
                        .ConfigureAwait(false);
                    return df switch
                    {
                        (not null, 0) => new DiskListRead(df.Output, null, DiskListStatus.Complete),
                        (not null, DiskListPartialExitStatus) => new DiskListRead(df.Output, null, DiskListStatus.Partial),
                        (_, DiskListTimedOutExitStatus) => new DiskListRead(null, null, DiskListStatus.TimedOut),
                        _ => new DiskListRead(null, null, DiskListStatus.Failed)
                    };
                },
                cancellationToken)
            .ConfigureAwait(false);

        return new LinuxMetricsRawData
        {
            FirstCpuStat = firstCpuStat,
            SecondCpuStat = secondCpuStat,
            MemInfo = memInfo,
            RootFileSystem = rootFileSystem,
            Uptime = uptime,
            Hostname = hostname,
            OsRelease = osRelease,
            LoadAverage = loadAverage,
            DiskList = diskList.DiskList,
            DiskListStatus = diskList.Status
        };
    }

    private async Task<MacOsMetricsRawData> CollectMacOsDataAsync(
        SshOperationDeadline? deadline,
        CancellationToken cancellationToken)
    {
        // top -l 2 self-samples over ~1s; no external delay is required. All
        // commands run in this single authenticated session.
        var cpuTop = await TryExecuteCommandAsync(
                MacOsMetricsCommandCatalog.CpuTop,
                DefaultOutputLimit,
                cancellationToken)
            .ConfigureAwait(false);
        var vmStat = await TryExecuteCommandAsync(
                MacOsMetricsCommandCatalog.VmStat,
                DefaultOutputLimit,
                cancellationToken)
            .ConfigureAwait(false);
        var physicalMemory = await TryExecuteCommandAsync(
                MacOsMetricsCommandCatalog.PhysicalMemory,
                SmallOutputLimit,
                cancellationToken)
            .ConfigureAwait(false);
        var rootFileSystem = await TryExecuteCommandAsync(
                MacOsMetricsCommandCatalog.RootFileSystem,
                DefaultOutputLimit,
                cancellationToken)
            .ConfigureAwait(false);
        var bootTime = await TryExecuteCommandAsync(
                MacOsMetricsCommandCatalog.BootTime,
                SmallOutputLimit,
                cancellationToken)
            .ConfigureAwait(false);
        var hostname = await TryExecuteCommandAsync(
                MacOsMetricsCommandCatalog.Hostname,
                SmallOutputLimit,
                cancellationToken)
            .ConfigureAwait(false);
        var swVers = await TryExecuteCommandAsync(
                MacOsMetricsCommandCatalog.SwVers,
                SmallOutputLimit,
                cancellationToken)
            .ConfigureAwait(false);
        var loadAverage = await TryExecuteCommandAsync(
                MacOsMetricsCommandCatalog.LoadAverage,
                SmallOutputLimit,
                cancellationToken)
            .ConfigureAwait(false);

        // Last, both under one limit; mount only runs when df gave a list.
        var diskList = await RunDiskListAsync(
                deadline,
                async token =>
                {
                    var df = await ExecuteCatalogCommandAsync(
                            MacOsMetricsCommandCatalog.DiskList,
                            DefaultOutputLimit,
                            token)
                        .ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (df is not (not null, 0 or DiskListPartialExitStatus))
                    {
                        return new DiskListRead(null, null, DiskListStatus.Failed);
                    }

                    var mount = await TryExecuteCommandAsync(
                            MacOsMetricsCommandCatalog.MountList,
                            DefaultOutputLimit,
                            token)
                        .ConfigureAwait(false);
                    if (mount is null)
                    {
                        return new DiskListRead(null, null, DiskListStatus.Failed);
                    }

                    return new DiskListRead(
                        df.Output,
                        mount,
                        df.ExitStatus == 0 ? DiskListStatus.Complete : DiskListStatus.Partial);
                },
                cancellationToken)
            .ConfigureAwait(false);

        return new MacOsMetricsRawData
        {
            CpuTop = cpuTop,
            VmStat = vmStat,
            PhysicalMemory = physicalMemory,
            RootFileSystem = rootFileSystem,
            BootTime = bootTime,
            Hostname = hostname,
            SwVers = swVers,
            LoadAverage = loadAverage,
            DiskList = diskList.DiskList,
            MountList = diskList.MountList,
            DiskListStatus = diskList.Status
        };
    }

    /// <summary>
    /// The disk list's own limit (SVA-71). A dead network mount can hang <c>df</c>; that must cost only the list, never
    /// the snapshot. The list gets <see cref="DiskListLimit"/>, cut so it still ends <see cref="DiskListMargin"/> before
    /// the operation's deadline, and is skipped when less than <see cref="DiskListMinimum"/> is left. When this limit
    /// fires, the list is null and the collection goes on. A cancellation by the caller (or the operation's own
    /// timeout) still throws, as for any other command. Stopping a command closes only its channel; the session stays
    /// open for phase 2.
    /// SVA-71 PR 2: the result says how the list ended (<see cref="DiskListStatus"/>). A list paused after a recent
    /// timeout (<see cref="SshOperationDeadline.DiskListPaused"/>) is not run. Any other SSH error on the list costs
    /// only the list while the session is still connected; once the connection is gone it throws, as before.
    /// </summary>
    private async Task<DiskListRead> RunDiskListAsync(
        SshOperationDeadline? deadline,
        Func<CancellationToken, Task<DiskListRead>> read,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (deadline?.DiskListPaused == true)
        {
            return new DiskListRead(null, null, DiskListStatus.Paused);
        }

        var limit = DiskListLimitFor(deadline?.Remaining);
        if (limit is null)
        {
            return new DiskListRead(null, null, DiskListStatus.Skipped);
        }

        // SSH.NET can block synchronously opening a channel or waiting for the peer to close it.
        // Bound our wait independently of the command's cancellation callbacks and disposal.
        var stop = new CancellationTokenSource();
        var token = stop.Token;
        var pending = Task.Run(() => read(token), token);
        try
        {
            var result = await pending.WaitAsync(limit.Value, deadline?.Clock ?? TimeProvider.System, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception exception) when (exception is TimeoutException or Renci.SshNet.Common.SshOperationTimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new DiskListRead(null, null, DiskListStatus.TimedOut);
        }
        catch (Renci.SshNet.Common.SshException) when (!cancellationToken.IsCancellationRequested && IsSessionConnected())
        {
            // A refused or failed channel on a live session: lose only the list, never the snapshot. Anything that is
            // not an SSH error still throws, so a bug never passes for a missing list.
            return new DiskListRead(null, null, DiskListStatus.Failed);
        }
        finally
        {
            if (pending.IsCompleted)
            {
                _ = pending.Exception;
                stop.Dispose();
            }
            else
            {
                _ = StopDiskListAsync(stop, pending);
            }
        }
    }

    private bool IsSessionConnected()
    {
        try
        {
            return _isConnected?.Invoke() ?? _client.IsConnected;
        }
        catch
        {
            return false;
        }
    }

    private static async Task StopDiskListAsync(CancellationTokenSource stop, Task pending)
    {
        using (stop)
        {
            // The snapshot is already independent of this channel. Observe any late failure without logging output.
            await Task.WhenAll(stop.CancelAsync(), pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>The disk list's limit for what is left of the operation's budget; null when there is too little left.</summary>
    internal static TimeSpan? DiskListLimitFor(TimeSpan? remaining)
    {
        var limit = DiskListLimit;
        if (remaining is { } left && left - DiskListMargin < limit)
        {
            limit = left - DiskListMargin;
        }

        return limit < DiskListMinimum ? null : limit;
    }

    private async Task<(WorkloadRawData Data, ServerOperatingSystem EffectiveOperatingSystem)>
        CollectWorkloadsDataAsync(
            WorkloadCollectionPlan plan,
            CancellationToken cancellationToken)
    {
        // Resolve the effective OS inside this trusted, already-authenticated session (no extra SSH
        // session). A server configured as Auto/Unknown is detected with the same read-only `uname -s`
        // used by M3 host detection; a concrete configured OS is trusted as-is. The service commands are
        // then selected from the effective OS. Mapping the OS to a ServiceManager stays in the Core policy.
        var effectiveOperatingSystem = plan.OperatingSystem;
        if (effectiveOperatingSystem is ServerOperatingSystem.Auto or ServerOperatingSystem.Unknown)
        {
            var uname = await TryExecuteCommandAsync("uname -s", SmallOutputLimit, cancellationToken)
                .ConfigureAwait(false);
            effectiveOperatingSystem = SshOperatingSystemParser.ParseUname(uname);
        }

        var includeSystemd = effectiveOperatingSystem == ServerOperatingSystem.Linux;
        var includeLaunchd = effectiveOperatingSystem == ServerOperatingSystem.MacOS;

        RemoteCommandOutcome? dockerVersion = null;
        RemoteCommandOutcome? dockerPs = null;
        RemoteCommandOutcome? systemdListUnits = null;
        RemoteCommandOutcome? systemdUnitFiles = null;
        RemoteCommandOutcome? launchdPrintSystem = null;

        if (plan.IncludeDocker)
        {
            dockerVersion = await ExecuteDetailedAsync(
                    DockerCommandCatalog.Version,
                    SmallOutputLimit,
                    cancellationToken)
                .ConfigureAwait(false);

            // Only list containers when the daemon answered the version probe; otherwise the availability
            // is already decided from the probe's exit/stderr and ps would just fail the same way.
            if (dockerVersion.ExitStatus == 0)
            {
                dockerPs = await ExecuteDetailedAsync(
                        DockerCommandCatalog.ContainerList,
                        WorkloadListOutputLimit,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        if (includeSystemd)
        {
            systemdListUnits = await ExecuteDetailedAsync(
                    SystemdCommandCatalog.ListUnits,
                    WorkloadListOutputLimit,
                    cancellationToken)
                .ConfigureAwait(false);

            // Enablement is a second command; skip it if the manager did not answer list-units.
            if (systemdListUnits.ExitStatus == 0)
            {
                systemdUnitFiles = await ExecuteDetailedAsync(
                        SystemdCommandCatalog.ListUnitFiles,
                        WorkloadListOutputLimit,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        if (includeLaunchd)
        {
            launchdPrintSystem = await ExecuteDetailedAsync(
                    LaunchdCommandCatalog.PrintSystem,
                    WorkloadListOutputLimit,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        var data = new WorkloadRawData
        {
            DockerVersion = dockerVersion,
            DockerPs = dockerPs,
            SystemdListUnits = systemdListUnits,
            SystemdListUnitFiles = systemdUnitFiles,
            LaunchdPrintSystem = launchdPrintSystem
        };

        return (data, effectiveOperatingSystem);
    }

    /// <summary>
    /// Runs one catalog command and captures its exit status plus bounded, strictly-decoded stdout and
    /// stderr. Unlike <see cref="TryExecuteCommandAsync"/> (stdout-only), this keeps the exit/stderr that
    /// the pure availability classifier needs. Oversized stdout is reported via
    /// <see cref="RemoteCommandOutcome.OutputExceededLimit"/> without exposing the raw output.
    /// </summary>
    private Task<RemoteCommandOutcome> ExecuteDetailedAsync(
        string commandText,
        int outputLimit,
        CancellationToken cancellationToken) =>
        ExecuteDetailedAsync(commandText, outputLimit, connectionInfo.Timeout, cancellationToken);

    /// <summary>
    /// Phase 2: one probe's constant script, as ONE exec of <c>sh -s</c> with the script on standard input
    /// (<see cref="ProbeShellInvocation"/>), with the probe's own output cap and timeout. Its output goes only to the
    /// probe's sink; nothing here logs it, nor the script.
    /// </summary>
    private async Task<RemoteProbeExecution> ExecuteProbeAsync(
        RemoteProbeRequest request,
        CancellationToken cancellationToken)
    {
        var outcome = await ExecuteDetailedAsync(
                ProbeShellInvocation.CommandText,
                request.OutputLimitBytes,
                request.Timeout,
                cancellationToken,
                ProbeShellInvocation.StandardInput(request.Command))
            .ConfigureAwait(false);
        return new RemoteProbeExecution(
            outcome.WasExecuted,
            outcome.ExitStatus,
            outcome.StandardOutput,
            outcome.StandardError,
            outcome.OutputExceededLimit);
    }

    /// <summary>
    /// One registered read: ONE exec of the constant <c>sh -s</c>, with the fixed first line and the script on standard
    /// input (<see cref="RemoteReadInvocation"/>), with the read's own output cap and timeout. A user-started action
    /// (<see cref="RemoteActionInvocation"/>) takes this same path, with its script as the command and only its payload on
    /// standard input. The command text must match the exec's kind: a read runs only <c>sh -s</c>, an action only a
    /// rule-valid <c>sh -c '&lt;script&gt;'</c>. Anything else, a mix of the two included, is refused before anything runs.
    /// Only standard output is kept: standard error is read to its end and dropped, at any size, so a script that writes
    /// much to it (as <c>docker logs</c> does) still returns its output. Nothing here logs the standard input or the
    /// output.
    /// </summary>
    private async Task<RemoteReadExecution> ExecuteReadAsync(RemoteReadExec read, CancellationToken cancellationToken)
    {
        var allowed = read.Kind switch
        {
            RemoteExecKind.Read => string.Equals(read.CommandText, ProbeShellInvocation.CommandText, StringComparison.Ordinal),
            RemoteExecKind.Action => RemoteActionInvocation.IsActionCommand(read.CommandText),
            _ => false,
        };
        if (!allowed)
        {
            throw new InvalidOperationException("The command text does not match the exec's kind.");
        }

        using var timeout = new CancellationTokenSource(read.Timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            var outcome = await ExecuteDetailedAsync(
                    read.CommandText,
                    read.OutputLimitBytes,
                    read.Timeout,
                    linked.Token,
                    read.StandardInput,
                    keepErrorOutput: false)
                .ConfigureAwait(false);
            return new RemoteReadExecution(
                outcome.WasExecuted,
                outcome.ExitStatus,
                outcome.OutputExceededLimit ? null : outcome.StandardOutput,
                outcome.OutputExceededLimit,
                TimedOut: false);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
                                          && (timeout.IsCancellationRequested
                                              || exception is Renci.SshNet.Common.SshOperationTimeoutException))
        {
            return new RemoteReadExecution(false, null, null, false, TimedOut: true);
        }
    }

    private async Task<RemoteCommandOutcome> ExecuteDetailedAsync(
        string commandText,
        int outputLimit,
        TimeSpan commandTimeout,
        CancellationToken cancellationToken,
        byte[]? standardInput = null,
        bool keepErrorOutput = true)
    {
        using var command = _createCommand(_client, commandText, commandTimeout);
        using var commandCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var executeTask = command.ExecuteAsync(commandCancellation.Token);
        var outputTask = StopOnOutputLimitAsync(
            BoundedRemoteOutputReader.ReadAsync(command.OutputStream, outputLimit, commandCancellation.Token),
            commandCancellation);

        // Kept error output is capped like any output; dropped error output is drained, so it never fails the exec.
        var errorTask = keepErrorOutput
            ? StopOnOutputLimitAsync(
                BoundedRemoteOutputReader.ReadAsync(command.ExtendedOutputStream, ErrorOutputLimit, commandCancellation.Token),
                commandCancellation)
            : BoundedRemoteOutputReader.DrainAsync(command.ExtendedOutputStream, commandCancellation.Token);

        try
        {
            if (standardInput is not null)
            {
                await WriteStandardInputAsync(
                        command,
                        standardInput,
                        commandCancellation,
                        executeTask,
                        outputTask,
                        errorTask)
                    .ConfigureAwait(false);
            }

            await Task.WhenAll(executeTask, outputTask, errorTask).ConfigureAwait(false);
            return new RemoteCommandOutcome
            {
                WasExecuted = true,
                ExitStatus = command.ExitStatus,
                StandardOutput = Decode(await outputTask.ConfigureAwait(false)),
                StandardError = Decode(await errorTask.ConfigureAwait(false)),
                OutputExceededLimit = false
            };
        }
        catch (Exception) when (ExceededOutputLimit(outputTask) || ExceededOutputLimit(errorTask))
        {
            // Every task has ended by now. Whatever surfaced first (the command's own cancellation or timeout), the
            // oversized output is the outcome.
            return new RemoteCommandOutcome
            {
                WasExecuted = true,
                ExitStatus = command.ExitStatus,
                StandardOutput = null,
                StandardError = null,
                OutputExceededLimit = true
            };
        }
    }

    /// <summary>
    /// Writes the probe script and closes standard input. A failed write (the channel closed because <c>sh</c> already
    /// exited, or the caller cancelled) stops the command and drains its three tasks before the failure goes up, so
    /// none is left unobserved until the command is disposed. The failure carries neither the script nor any output.
    /// </summary>
    private static async Task WriteStandardInputAsync(
        IRemoteCommand command,
        byte[] standardInput,
        CancellationTokenSource commandCancellation,
        Task executeTask,
        Task outputTask,
        Task errorTask)
    {
        try
        {
            // Disposing the stream sends EOF, so `sh -s` ends after the script's last line.
            await using var input = command.CreateInputStream();
            await input.WriteAsync(standardInput, commandCancellation.Token).ConfigureAwait(false);
        }
        catch
        {
            commandCancellation.Cancel();
            try
            {
                await Task.WhenAll(executeTask, outputTask, errorTask).ConfigureAwait(false);
            }
            catch
            {
                // Draining after a failed write must not replace the write's own failure.
            }

            throw;
        }
    }

    /// <summary>
    /// Stops the command as soon as <paramref name="reader"/> goes over its limit (SVA-44). A reader that stopped
    /// reading leaves the remote command blocked on a full channel, so waiting for it would last until the command
    /// timeout, and that timeout would then surface instead of the oversized output.
    /// </summary>
    private static async Task<byte[]> StopOnOutputLimitAsync(Task<byte[]> reader, CancellationTokenSource commandCancellation)
    {
        try
        {
            return await reader.ConfigureAwait(false);
        }
        catch (RemoteOutputLimitException)
        {
            await commandCancellation.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static bool ExceededOutputLimit(Task reader) =>
        reader.IsFaulted && reader.Exception.InnerExceptions.Any(static exception => exception is RemoteOutputLimitException);

    private static string? Decode(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>
    /// Runs one catalog command and returns its standard output, or null for an exit status other than 0, oversized
    /// output or bad UTF-8.
    /// </summary>
    private async Task<string?> TryExecuteCommandAsync(
        string commandText,
        int outputLimit,
        CancellationToken cancellationToken)
    {
        var result = await ExecuteCatalogCommandAsync(commandText, outputLimit, cancellationToken).ConfigureAwait(false);
        return result.ExitStatus == 0 ? result.Output : null;
    }

    /// <summary>
    /// Runs one catalog command and returns its standard output (null when oversized or not UTF-8) and its exit status
    /// (null when the server sent none or the output was oversized). The disk list reads the status itself (SVA-71).
    /// </summary>
    private async Task<(string? Output, int? ExitStatus)> ExecuteCatalogCommandAsync(
        string commandText,
        int outputLimit,
        CancellationToken cancellationToken)
    {
        // The same SSH.NET command as SshNetRemoteCommand.Create makes; the seam lets a test run a whole collection.
        using var command = _createCommand(_client, commandText, connectionInfo.Timeout);
        using var commandCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var executeTask = command.ExecuteAsync(commandCancellation.Token);
        var outputTask = StopOnOutputLimitAsync(
            BoundedRemoteOutputReader.ReadAsync(command.OutputStream, outputLimit, commandCancellation.Token),
            commandCancellation);
        var errorTask = StopOnOutputLimitAsync(
            BoundedRemoteOutputReader.ReadAsync(command.ExtendedOutputStream, ErrorOutputLimit, commandCancellation.Token),
            commandCancellation);

        try
        {
            await Task.WhenAll(executeTask, outputTask, errorTask).ConfigureAwait(false);
            var exitStatus = command.ExitStatus is >= 0 ? command.ExitStatus : null;
            if (exitStatus is null)
            {
                return (null, null);
            }

            return (StrictUtf8.GetString(await outputTask.ConfigureAwait(false)), exitStatus);
        }
        catch (Exception) when (ExceededOutputLimit(outputTask) || ExceededOutputLimit(errorTask))
        {
            // Oversized output is an unavailable individual source. Do not
            // expose the remote output or replace it with a fabricated zero.
            return (null, null);
        }
        catch (DecoderFallbackException)
        {
            return (null, null);
        }
    }

    /// <summary>What the disk list read and how it ended (SVA-71 PR 2).</summary>
    private readonly record struct DiskListRead(string? DiskList, string? MountList, DiskListStatus Status);

    private enum SessionOperation
    {
        Connect,
        DetectOperatingSystem,
        CollectLinuxMetrics,
        CollectMacOsMetrics,
        CollectWorkloads,
        RunRead
    }
}
