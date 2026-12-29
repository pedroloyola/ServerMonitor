using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using ServerMonitor.Core.Alerts;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Interfaces;
using ServerMonitor.Core.Monitoring;

namespace ServerMonitor.App.Services;

/// <summary>
/// Converts M6 monitoring-state transitions into privacy-preserving local notifications.
/// The state event handler performs only a synchronous snapshot/policy decision and queues
/// an immutable intent; platform notification work runs outside the producer thread.
/// <para>
/// SVA-16: a first known reading (app start, a re-added server, a return from Unknown) alerts when it is a problem
/// (Offline or Critical). An Offline first reading only counts from the second consecutive failure, so one network
/// hiccup at start alerts nothing. The last problem actually shown per server Id is kept in
/// <see cref="IAlertStateStore"/>, so the same ongoing problem never alerts again, also after a restart; a Healthy or
/// Warning reading closes it, and removing the server deletes it.
/// </para>
/// </summary>
public sealed class ServerAlertCoordinator : IServerAlertCoordinator, IAsyncDisposable
{
    internal static readonly TimeSpan DefaultCooldown = TimeSpan.FromMinutes(5);

    private readonly IServerMonitoringStateStore _stateStore;
    private readonly IServerService _serverService;
    private readonly INotificationSettingsService _settings;
    private readonly IUserNotificationService _notificationService;
    private readonly ILocalizationService _localization;
    private readonly IAlertStateStore _alertState;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ServerAlertCoordinator> _logger;
    private readonly TimeSpan _cooldown;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, ServerMonitoringState> _baselines = [];
    private readonly Dictionary<(Guid ServerId, ServerAlertCategory Category), DateTimeOffset> _lastAlerts = [];

    // SVA-12: each baseline is stamped from one coordinator-wide, never-reused epoch. Removal drops the stamp and a
    // re-added server (same Id) gets a fresh one, so an intent queued before the removal can never match again (no
    // ABA), and the map holds exactly one entry per baselined server (bounded).
    private readonly Dictionary<Guid, long> _baselineEpochs = [];
    private long _epoch;

    // SVA-16: the open problem (Offline or Critical) per server, stamped from a never-reused counter whenever it opens
    // or changes. An intent carries the stamp it saw; a delivery whose problem closed (or changed) meanwhile records
    // nothing. Unknown readings leave it as it is. _notified is what alert-state.json holds.
    private readonly Dictionary<Guid, (ServerHealth Health, long Stamp)> _openProblems = [];
    private readonly Dictionary<Guid, NotifiedProblem> _notified = [];
    private long _problemStamp;
    private bool _notifiedDirty;
    private int _persisting;  // 1 while one caller writes alert-state.json (see PersistNotifiedIfDirty)

    /// <summary>SVA-16: an Offline first reading alerts only from this many consecutive failed cycles.</summary>
    internal const int FirstReadingOfflineFailures = 2;

    private Channel<CoordinatorWork>? _intents;
    private CancellationTokenSource? _lifetime;
    private Task? _worker;
    private int _settingsGeneration;
    private bool _started;
    private bool _accepting;
    private bool _disposed;

    public ServerAlertCoordinator(
        IServerMonitoringStateStore stateStore,
        IServerService serverService,
        INotificationSettingsService settings,
        IUserNotificationService notificationService,
        ILocalizationService localization,
        IAlertStateStore alertState,
        ILogger<ServerAlertCoordinator> logger,
        TimeProvider? timeProvider = null,
        TimeSpan? cooldown = null)
    {
        _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
        _serverService = serverService ?? throw new ArgumentNullException(nameof(serverService));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _notificationService = notificationService ?? throw new ArgumentNullException(nameof(notificationService));
        _localization = localization ?? throw new ArgumentNullException(nameof(localization));
        _alertState = alertState ?? throw new ArgumentNullException(nameof(alertState));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _cooldown = cooldown ?? DefaultCooldown;
        if (_cooldown <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(cooldown));
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
            {
                return Task.CompletedTask;
            }
        }

        // Read outside the gate: a small local file, and Read never throws.
        var notified = _alertState.Read();

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
            {
                return Task.CompletedTask;
            }

            cancellationToken.ThrowIfCancellationRequested();
            _baselines.Clear();
            _baselineEpochs.Clear();
            _openProblems.Clear();
            _notified.Clear();
            _notifiedDirty = false;
            foreach (var problem in notified)
            {
                _notified[problem.ServerId] = problem;
                _openProblems[problem.ServerId] = (problem.Health, ++_problemStamp);
            }

            foreach (var state in _stateStore.GetAll())
            {
                _baselines[state.ServerId] = state;
                _baselineEpochs[state.ServerId] = ++_epoch;
                TrackProblem(state.ServerId, state.Health);
            }

            _intents = Channel.CreateUnbounded<CoordinatorWork>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false
            });
            _lifetime = new CancellationTokenSource();
            // SVA-16: first, drop records of servers that no longer exist (deleted while the app was not running).
            if (_notified.Count > 0)
            {
                _intents.Writer.TryWrite(new PruneWork());
            }
            _worker = ProcessIntentsAsync(_intents.Reader, _lifetime.Token);
            _stateStore.StateChanged += OnStateChanged;
            _settings.NotificationsEnabledChanged += OnNotificationsEnabledChanged;
            _started = true;
            _accepting = true;
        }

        _logger.LogInformation("Server alert coordinator started.");
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Channel<CoordinatorWork>? intents;
        Task? worker;
        CancellationTokenSource? lifetime;

        lock (_gate)
        {
            if (!_started)
            {
                return;
            }

            _started = false;
            if (_accepting)
            {
                _accepting = false;
                _stateStore.StateChanged -= OnStateChanged;
                _settings.NotificationsEnabledChanged -= OnNotificationsEnabledChanged;
            }
            intents = _intents;
            worker = _worker;
            lifetime = _lifetime;
            _intents = null;
            _worker = null;
            _lifetime = null;
            intents?.Writer.TryComplete();
            lifetime?.Cancel();
        }

        try
        {
            if (worker is not null)
            {
                await worker.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller's shutdown bound elapsed; the lifetime token above has already
            // fenced callbacks and the worker is unwinding.
        }
        finally
        {
            lifetime?.Cancel();
            lifetime?.Dispose();
        }

        // SVA-16: a problem closed just before shutdown is saved even if the worker never got to it.
        PersistNotifiedIfDirty();
        _logger.LogInformation("Server alert coordinator stopped.");
    }

    public void BeginShutdown()
    {
        CancellationTokenSource? lifetime;
        lock (_gate)
        {
            if (!_started || !_accepting)
            {
                return;
            }

            _accepting = false;
            _settingsGeneration++;
            _stateStore.StateChanged -= OnStateChanged;
            _settings.NotificationsEnabledChanged -= OnNotificationsEnabledChanged;
            _intents?.Writer.TryComplete();
            lifetime = _lifetime;
        }

        // Fence the platform boundary before cancelling/draining the alert worker. If a
        // delivery raced past policy evaluation, the platform rejects it synchronously.
        _notificationService.BeginShutdown();
        lifetime?.Cancel();
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        await StopAsync(CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Test seam (SVA-12): sizes of the per-server state maps, to prove removal leaves nothing behind.</summary>
    internal (int Baselines, int BaselineEpochs, int Cooldowns) GetTrackedStateCounts()
    {
        lock (_gate)
        {
            return (_baselines.Count, _baselineEpochs.Count, _lastAlerts.Count);
        }
    }

    /// <summary>Test seam (SVA-16): open problems tracked and notified problems kept (what alert-state.json holds).</summary>
    internal (int OpenProblems, int Notified) GetProblemCounts()
    {
        lock (_gate)
        {
            return (_openProblems.Count, _notified.Count);
        }
    }

    /// <summary>Deterministic test seam that completes after all earlier queued intents.</summary>
    internal Task FlushAsync()
    {
        lock (_gate)
        {
            if (!_started || !_accepting || _intents is null)
            {
                return Task.CompletedTask;
            }

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_intents.Writer.TryWrite(new FlushWork(completion)))
            {
                completion.TrySetResult();
            }

            return completion.Task;
        }
    }

    private void OnStateChanged(object? sender, Guid serverId)
    {
        if (!_stateStore.TryGet(serverId, out var snapshot))
        {
            lock (_gate)
            {
                _baselines.Remove(serverId);
                _baselineEpochs.Remove(serverId);  // retires the epoch: in-flight intents for this Id can't reserve
                foreach (var key in _lastAlerts.Keys
                             .Where(candidate => candidate.ServerId == serverId)
                             .ToArray())
                {
                    _lastAlerts.Remove(key);
                }

                // SVA-16: removing a server deletes its notified problem.
                _openProblems.Remove(serverId);
                if (_notified.Remove(serverId))
                {
                    MarkNotifiedChanged();
                }
            }

            return;
        }

        AlertIntent? intent = null;
        lock (_gate)
        {
            if (!_started || !_accepting || _intents is null)
            {
                return;
            }

            // SVA-16: a server seen for the first time starts from Unknown, so its first known reading is evaluated
            // like a return from Unknown. A first Offline reading counts only from the second consecutive failure:
            // until then it is kept as Unknown, so one failed cycle (a network hiccup at start) alerts nothing.
            var hasBaseline = _baselines.TryGetValue(serverId, out var previous);
            var previousHealth = hasBaseline ? previous!.Health : ServerHealth.Unknown;
            var observed = snapshot;
            if (previousHealth == ServerHealth.Unknown &&
                snapshot.Health == ServerHealth.Offline &&
                snapshot.ConsecutiveFailures < FirstReadingOfflineFailures)
            {
                observed = snapshot with { Health = ServerHealth.Unknown };
            }

            _baselines[serverId] = observed;
            if (!hasBaseline)
            {
                _baselineEpochs[serverId] = ++_epoch;
            }

            TrackProblem(serverId, observed.Health);
            var decision = ServerAlertPolicy.Evaluate(previousHealth, observed.Health);
            if (decision is null || !_settings.NotificationsEnabled)
            {
                return;
            }

            // SVA-71 PR 2: a disk that left the state is not "back to normal". Only that recovery is silenced, never
            // a problem alert; the baseline above still moves on, so the next change is judged from Healthy.
            if (decision.Category == ServerAlertCategory.Recovery
                && observed.RecoveryIsSilent
                && previousHealth is ServerHealth.Warning or ServerHealth.Critical)
            {
                return;
            }

            var problemStamp = _openProblems.TryGetValue(serverId, out var open) ? open.Stamp : 0;

            // Safe indexer: keys(_baselines) == keys(_baselineEpochs), always written as a pair under _gate.
            intent = new AlertIntent(serverId, decision, _settingsGeneration, _baselineEpochs[serverId], problemStamp);
            _intents.Writer.TryWrite(intent);
        }
    }

    private void OnNotificationsEnabledChanged(object? sender, EventArgs args)
    {
        lock (_gate)
        {
            // Every preference change fences intents evaluated under the earlier setting.
            // Baselines remain current because monitoring observations continue normally.
            _settingsGeneration++;
        }
    }

    private async Task ProcessIntentsAsync(ChannelReader<CoordinatorWork> reader, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var intent in reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (intent is AlertIntent alert)
                {
                    await ProcessIntentAsync(alert, cancellationToken).ConfigureAwait(false);
                }
                else if (intent is PruneWork)
                {
                    await PruneNotifiedAsync(cancellationToken).ConfigureAwait(false);
                }
                else if (intent is PersistWork)
                {
                    PersistNotifiedIfDirty();
                }
                else if (intent is FlushWork flush)
                {
                    flush.Completion.TrySetResult();
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal lifecycle cancellation.
        }
        finally
        {
            while (reader.TryRead(out var remaining))
            {
                if (remaining is FlushWork flush)
                {
                    flush.Completion.TrySetCanceled(cancellationToken);
                }
            }
        }
    }

    private async Task ProcessIntentAsync(AlertIntent intent, CancellationToken cancellationToken)
    {
        try
        {
            if (!CanDeliver(intent))
            {
                return;
            }

            // Resolve against configured servers at delivery time. This deliberately includes
            // hidden servers and excludes discovery-only records, which never enter IServerService.
            var servers = await _serverService.GetAllAsync(cancellationToken).ConfigureAwait(false);
            var server = servers.FirstOrDefault(candidate => candidate.Id == intent.ServerId);
            if (server is null)
            {
                return;
            }

            var alertKey = (intent.ServerId, intent.Decision.Category);
            lock (_gate)
            {
                // SVA-13: re-checked in the same critical section as the cooldown, so a removal landing while the
                // server was being resolved fences this intent before anything is shown.
                if (!CanDeliver(intent))
                {
                    return;
                }

                var now = _timeProvider.GetUtcNow();
                if (!IsPriorityEscalation(intent.Decision) &&
                    _lastAlerts.TryGetValue(alertKey, out var lastAlert) &&
                    now - lastAlert < _cooldown)
                {
                    _logger.LogDebug(
                        "Suppressed {Category} notification for server {ServerId} by cooldown.",
                        intent.Decision.Category,
                        intent.ServerId);
                    return;
                }
            }

            var notification = CreateNotification(server.Name, intent);
            var delivered = await _notificationService.ShowAsync(notification, cancellationToken).ConfigureAwait(false);
            if (!delivered)
            {
                // UI.12 C-E2: nothing reached Windows (not registered, OS setting off, platform failure). Not "Sent", and
                // no cooldown: the next real transition must be able to notify.
                _logger.LogDebug(
                    "{Category} notification for server {ServerId} was not delivered; no cooldown reserved.",
                    intent.Decision.Category,
                    intent.ServerId);
                return;
            }

            lock (_gate)
            {
                // Reserve cooldown only after the notification boundary completed. An intent
                // fenced by a settings change, a removed server, cancellation or a failed
                // delivery must not suppress the next real transition. SVA-12: a server removed after this
                // intent was queued (even if its Id was re-added since) retired the epoch this intent
                // carries; writing here would re-create an orphan cooldown for the removed/re-added Id.
                if (IsCurrentEpoch(intent))
                {
                    _lastAlerts[alertKey] = _timeProvider.GetUtcNow();
                    RecordNotifiedProblem(intent);
                }
            }

            PersistNotifiedIfDirty();
            _logger.LogDebug(
                "Sent {Category} notification for server {ServerId}.",
                intent.Decision.Category,
                intent.ServerId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal lifecycle cancellation.
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                exception,
                "Failed to show {Category} notification for server {ServerId}.",
                intent.Decision.Category,
                intent.ServerId);
        }
    }

    private bool CanDeliver(AlertIntent intent)
    {
        lock (_gate)
        {
            return _started &&
                _accepting &&
                _settings.NotificationsEnabled &&
                intent.SettingsGeneration == _settingsGeneration &&
                IsCurrentEpoch(intent) &&
                !IsAlreadyNotified(intent);
        }
    }

    // SVA-13: an intent queued before its server was removed carries a retired epoch; if the same Id was re-added since,
    // its alert describes the old server and is dropped. SVA-16: this now holds for Offline and Critical too (they used
    // to be shown anyway): a server that is still monitored starts again from Unknown, so its own first Offline or
    // Critical reading alerts once, and showing the stale one as well would make two. Caller holds _gate.
    private bool IsCurrentEpoch(AlertIntent intent) =>
        _baselineEpochs.TryGetValue(intent.ServerId, out var epoch) && epoch == intent.BaselineEpoch;

    // SVA-16: a first reading after Unknown that shows the problem already notified for this server (the same ongoing
    // problem, e.g. after a restart) is not shown again. Caller holds _gate.
    private bool IsAlreadyNotified(AlertIntent intent) =>
        intent.Decision.PreviousHealth == ServerHealth.Unknown &&
        _notified.TryGetValue(intent.ServerId, out var notified) &&
        notified.Health == intent.Decision.CurrentHealth;

    // Offline and Critical escalations bypass cooldowns. SVA-16: so does Unknown -> Critical: a problem that closed
    // (Healthy) and came back after Unknown is a new one, and the record above already stops repeats of the same one.
    private static bool IsPriorityEscalation(ServerAlertDecision decision) =>
        decision.CurrentHealth == ServerHealth.Offline ||
        decision.CurrentHealth == ServerHealth.Critical &&
        decision.PreviousHealth is ServerHealth.Healthy or ServerHealth.Warning or ServerHealth.Unknown;

    /// <summary>
    /// SVA-16: opens, changes or closes the server's problem for a known reading. Healthy and Warning close it; Offline
    /// and Critical open it (a new stamp when it changes); Unknown leaves it. A notified problem that no longer matches
    /// the open one is deleted. Caller holds _gate.
    /// </summary>
    private void TrackProblem(Guid serverId, ServerHealth health)
    {
        if (health == ServerHealth.Unknown)
        {
            return;
        }

        var isProblem = health is ServerHealth.Offline or ServerHealth.Critical;
        var hasOpen = _openProblems.TryGetValue(serverId, out var open);
        if (isProblem && (!hasOpen || open.Health != health))
        {
            _openProblems[serverId] = (health, ++_problemStamp);
        }
        else if (!isProblem && hasOpen)
        {
            _openProblems.Remove(serverId);
        }

        if (_notified.TryGetValue(serverId, out var notified) && (!isProblem || notified.Health != health))
        {
            _notified.Remove(serverId);
            MarkNotifiedChanged();
        }
    }

    /// <summary>
    /// SVA-16: after an Offline or Critical notification was delivered, keeps it as the server's notified problem -
    /// only while that same problem is still open (not closed or changed while it was being shown). Caller holds _gate
    /// and has checked the epoch.
    /// </summary>
    private void RecordNotifiedProblem(AlertIntent intent)
    {
        if (intent.Decision.Category is not (ServerAlertCategory.Offline or ServerAlertCategory.Critical) ||
            !_openProblems.TryGetValue(intent.ServerId, out var open) ||
            open.Stamp != intent.ProblemStamp ||
            open.Health != intent.Decision.CurrentHealth)
        {
            return;
        }

        _notified[intent.ServerId] = new NotifiedProblem(intent.ServerId, open.Health, _timeProvider.GetUtcNow());
        _notifiedDirty = true;
    }

    /// <summary>Caller holds _gate. The file is written by the worker, never on the monitoring thread.</summary>
    private void MarkNotifiedChanged()
    {
        _notifiedDirty = true;
        if (_accepting)
        {
            _intents?.Writer.TryWrite(new PersistWork());
        }
    }

    /// <summary>
    /// One writer of alert-state.json at a time, and never under <c>_gate</c> during the file I/O. A caller that finds a
    /// write in progress (StopAsync after a timed-out drain, while the worker is still writing) leaves the record dirty
    /// and returns at once; the writer in progress checks it again after its write and writes the newer snapshot. So
    /// an older snapshot can never land after a newer one, and shutdown never waits for the file.
    /// </summary>
    private void PersistNotifiedIfDirty()
    {
        while (Interlocked.CompareExchange(ref _persisting, 1, 0) == 0)
        {
            var writeFailed = false;
            try
            {
                NotifiedProblem[]? snapshot = null;
                lock (_gate)
                {
                    if (_notifiedDirty)
                    {
                        _notifiedDirty = false;
                        snapshot = [.. _notified.Values];
                    }
                }

                if (snapshot is not null && !_alertState.TryWrite(snapshot))
                {
                    writeFailed = true;
                    lock (_gate)
                    {
                        _notifiedDirty = true;  // retried on the next change or at stop
                    }
                }
            }
            finally
            {
                Volatile.Write(ref _persisting, 0);
            }

            // Checked after releasing the writer slot: a change made while this call held it found the slot taken and
            // returned, so it is written here. A failed write is not retried in a loop.
            lock (_gate)
            {
                if (writeFailed || !_notifiedDirty)
                {
                    return;
                }
            }
        }
    }

    private async Task PruneNotifiedAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_serverService is IServerLoadStatusSource status &&
                await status.GetLoadStatusAsync(cancellationToken).ConfigureAwait(false) == ServerLoadStatus.Unavailable)
            {
                return;  // the list could not be read: keep every record rather than guess
            }

            var servers = await _serverService.GetAllAsync(cancellationToken).ConfigureAwait(false);
            var configured = servers.Select(server => server.Id).ToHashSet();
            lock (_gate)
            {
                foreach (var serverId in _notified.Keys.Where(id => !configured.Contains(id)).ToArray())
                {
                    _notified.Remove(serverId);
                    _openProblems.Remove(serverId);
                    _notifiedDirty = true;
                }
            }

            PersistNotifiedIfDirty();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal lifecycle cancellation.
        }
        catch (Exception exception)
        {
            _logger.LogWarning("Could not check notified problems against the server list ({Type}).", exception.GetType().Name);
        }
    }

    private UserNotification CreateNotification(string serverName, AlertIntent intent)
    {
        var safeName = NotificationPresentationSanitizer.SanitizeServerName(
            serverName,
            _localization.GetString("NotificationServerFallbackName"));
        var (titleKey, bodyKey) = intent.Decision.Category switch
        {
            ServerAlertCategory.Warning => ("NotificationWarningTitle", "NotificationWarningBodyFormat"),
            ServerAlertCategory.Critical => ("NotificationCriticalTitle", "NotificationCriticalBodyFormat"),
            ServerAlertCategory.Offline => ("NotificationOfflineTitle", "NotificationOfflineBodyFormat"),
            ServerAlertCategory.Recovery when intent.Decision.PreviousHealth == ServerHealth.Offline =>
                ("NotificationRecoveryTitle", "NotificationRecoveryOnlineBodyFormat"),
            ServerAlertCategory.Recovery => ("NotificationHealthyTitle", "NotificationHealthyBodyFormat"),
            _ => throw new ArgumentOutOfRangeException()
        };

        return new UserNotification(
            intent.ServerId,
            intent.Decision.Category,
            _localization.GetString(titleKey),
            string.Format(_localization.GetString(bodyKey), safeName));
    }

    private abstract record CoordinatorWork;

    private sealed record AlertIntent(
        Guid ServerId,
        ServerAlertDecision Decision,
        int SettingsGeneration,
        long BaselineEpoch,
        long ProblemStamp) : CoordinatorWork;

    private sealed record FlushWork(TaskCompletionSource Completion) : CoordinatorWork;

    private sealed record PruneWork : CoordinatorWork;

    private sealed record PersistWork : CoordinatorWork;
}
