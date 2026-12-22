using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ServerMonitor.Core.History;
using ServerMonitor.Infrastructure.Persistence;

namespace ServerMonitor.App.Services;

/// <summary>
/// The single writer that owns all persistence (ADR-015 §1/§9; spec §27, §29, §30). It initializes
/// the store, drains the bounded channel in coalesced batches into atomic transactions, and runs
/// retention at startup and once a day — all off any UI thread. Registered as an
/// <see cref="IHostedService"/> <b>before</b> the monitoring engine so, on reverse-order shutdown, it
/// stops <i>after</i> the engine stops producing: it then drains what remains within a bound and lets
/// shutdown proceed regardless (history never delays process exit).
/// </summary>
public sealed class HistoryWriterService : IHostedService
{
    private const int MaxBatchSize = 256;
    private static readonly TimeSpan RetentionInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan InitialRecoveryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaximumRecoveryDelay = TimeSpan.FromMinutes(1);

    private readonly HistorySampleChannel _channel;
    private readonly IServerHistoryStore _store;
    private readonly IServerHistoryDeletion? _deletion;
    private readonly HistoryStorageOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<HistoryWriterService> _logger;

    private CancellationTokenSource? _cts;
    private Task _consumeTask = Task.CompletedTask;
    private Task _retentionTask = Task.CompletedTask;
    private Task _recoveryTask = Task.CompletedTask;

    // SVA-18. Both sets are read and written only by the consumer loop (the single writer), so they need no lock.
    // Removed: every sample of these servers that reaches the writer afterwards is dropped, for the whole session,
    // whether or not their delete has succeeded yet. Pending: removed servers whose delete has not succeeded yet.
    private readonly HashSet<Guid> _removedServers = [];
    private readonly HashSet<Guid> _pendingDeletes = [];
    private volatile int _pendingDeleteCount;

    public HistoryWriterService(
        HistorySampleChannel channel,
        IServerHistoryStore store,
        HistoryStorageOptions options,
        ILogger<HistoryWriterService> logger,
        TimeProvider? timeProvider = null)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _deletion = store as IServerHistoryDeletion;
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Bounded, self-degrading initialization: a corrupt/locked database leaves the store
        // unavailable but never throws here, so app startup and monitoring proceed (spec §60).
        await _store.InitializeAsync(cancellationToken).ConfigureAwait(false);

        _cts = new CancellationTokenSource();
        _consumeTask = Task.Run(() => ConsumeAsync(_cts.Token), CancellationToken.None);
        _retentionTask = Task.Run(() => RetentionLoopAsync(_cts.Token), CancellationToken.None);
        var firstRecoveryAttemptUtc = _timeProvider.GetUtcNow() + InitialRecoveryDelay;
        _recoveryTask = Task.Run(
            () => InitializationRecoveryLoopAsync(firstRecoveryAttemptUtc, _cts.Token),
            CancellationToken.None);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // Stop accepting new samples, then let the consumer drain what remains within a bound.
        _channel.Complete();

        try
        {
            await _consumeTask.WaitAsync(DrainTimeout, _timeProvider, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException or TimeoutException)
        {
            _logger.LogDebug("History writer drain ended with {Reason}.", exception.GetType().Name);
        }

        _cts?.Cancel();
        _channel.FailPendingControls();

        var workers = Task.WhenAll(_consumeTask, _retentionTask, _recoveryTask);
        try
        {
            await workers
                .WaitAsync(TimeSpan.FromSeconds(2), _timeProvider, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException or TimeoutException)
        {
            // Shutdown must proceed regardless; nothing else to do.
        }

        var cts = _cts;
        _cts = null;
        if (cts is not null)
        {
            if (workers.IsCompleted)
            {
                cts.Dispose();
            }
            else
            {
                _ = workers.ContinueWith(
                    static (_, state) => ((CancellationTokenSource)state!).Dispose(),
                    cts,
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
    }

    /// <summary>
    /// Clears through the same FIFO as writes. This is the ordering boundary used by Settings:
    /// everything accepted before the barrier is flushed and then deleted before success is reported.
    /// </summary>
    public Task<bool> ClearAsync(CancellationToken cancellationToken = default) =>
        _channel.RequestClearAsync(cancellationToken);

    public Task<bool> ResetAsync(CancellationToken cancellationToken = default) =>
        _channel.RequestResetAsync(cancellationToken);

    /// <summary>
    /// SVA-18: deletes one removed server's history through the same FIFO as writes. From the moment the writer
    /// reaches the request, no sample of that server is written again in this session, even while the delete itself
    /// is still pending. True only when the store confirmed the delete; false when it is pending (retried after the
    /// store recovers, at the daily retention run and with the next removal; otherwise the retention period removes
    /// the rows) or the queue no longer accepts work. Never throws for a closed queue.
    /// </summary>
    public Task<bool> DeleteServerAsync(Guid serverId, CancellationToken cancellationToken = default) =>
        _channel.RequestDeleteServerAsync(serverId, cancellationToken);

    private async Task ConsumeAsync(CancellationToken cancellationToken)
    {
        var reader = _channel.Reader;
        var batch = new List<ServerHistorySample>(MaxBatchSize);
        try
        {
            while (await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                batch.Clear();
                while (reader.TryRead(out var item))
                {
                    if (item is HistorySampleItem sampleItem)
                    {
                        if (_removedServers.Contains(sampleItem.Sample.ServerId))
                        {
                            // A cycle that was still in flight when its server was removed (SVA-18).
                            continue;
                        }

                        batch.Add(sampleItem.Sample);
                        if (batch.Count == MaxBatchSize)
                        {
                            await FlushAsync(batch, cancellationToken).ConfigureAwait(false);
                        }

                        continue;
                    }

                    if (item is HistoryClearItem clearItem)
                    {
                        await FlushAsync(batch, cancellationToken).ConfigureAwait(false);
                        bool cleared;
                        try
                        {
                            cleared = await _store.ClearAsync(cancellationToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            clearItem.Completion.TrySetCanceled(cancellationToken);
                            throw;
                        }
                        catch (Exception exception)
                        {
                            _logger.LogError(
                                "History clear barrier failed unexpectedly. Type: {Type}.",
                                exception.GetType().Name);
                            cleared = false;
                        }

                        if (cleared)
                        {
                            ResolvePendingDeletes();
                        }

                        clearItem.Completion.TrySetResult(cleared);
                    }

                    if (item is HistoryResetItem resetItem)
                    {
                        await FlushAsync(batch, cancellationToken).ConfigureAwait(false);
                        bool reset;
                        try
                        {
                            reset = await _store.ResetAsync(cancellationToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            resetItem.Completion.TrySetCanceled(cancellationToken);
                            throw;
                        }
                        catch (Exception exception)
                        {
                            _logger.LogError(
                                "History reset barrier failed unexpectedly. Type: {Type}.",
                                exception.GetType().Name);
                            reset = false;
                        }

                        if (reset)
                        {
                            ResolvePendingDeletes();
                        }

                        resetItem.Completion.TrySetResult(reset);
                    }

                    if (item is HistoryDeleteServerItem deleteItem)
                    {
                        var serverId = deleteItem.ServerId;
                        // Mark first: from here on no sample of this server is written, whatever the delete returns.
                        // Its samples still in this batch are dropped rather than written and then deleted.
                        _removedServers.Add(serverId);
                        _pendingDeletes.Add(serverId);
                        _pendingDeleteCount = _pendingDeletes.Count;
                        batch.RemoveAll(sample => sample.ServerId == serverId);
                        try
                        {
                            await FlushAsync(batch, cancellationToken).ConfigureAwait(false);
                            await RunPendingDeletesAsync(cancellationToken).ConfigureAwait(false);
                        }
                        finally
                        {
                            // Never cancelled: a removal must not surface an exception in the UI.
                            deleteItem.Completion.TrySetResult(!_pendingDeletes.Contains(serverId));
                        }
                    }

                    if (item is HistoryDeleteRetryItem)
                    {
                        await FlushAsync(batch, cancellationToken).ConfigureAwait(false);
                        await RunPendingDeletesAsync(cancellationToken).ConfigureAwait(false);
                    }
                }

                await FlushAsync(batch, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled shutdown after the bounded drain window.
        }
        catch (Exception exception)
        {
            _logger.LogError("History writer loop ended unexpectedly. Type: {Type}.", exception.GetType().Name);
        }
        finally
        {
            _channel.FailPendingControls();
        }
    }

    /// <summary>Tries every pending delete once. A delete that is refused or fails stays pending.</summary>
    private async Task RunPendingDeletesAsync(CancellationToken cancellationToken)
    {
        if (_pendingDeletes.Count == 0 || _deletion is null)
        {
            return;
        }

        foreach (var serverId in _pendingDeletes.ToArray())
        {
            bool deleted;
            try
            {
                deleted = await _deletion.DeleteServerAsync(serverId, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    "History delete of a removed server failed unexpectedly. Type: {Type}.",
                    exception.GetType().Name);
                deleted = false;
            }

            if (deleted)
            {
                _pendingDeletes.Remove(serverId);
            }
        }

        _pendingDeleteCount = _pendingDeletes.Count;
        if (_pendingDeletes.Count > 0)
        {
            _logger.LogWarning(
                "History of {Count} removed server(s) could not be deleted yet; retried later, else removed by retention.",
                _pendingDeletes.Count);
        }
    }

    /// <summary>A successful Clear or Reset deleted every row, so no removed server's delete is pending any more.</summary>
    private void ResolvePendingDeletes()
    {
        _pendingDeletes.Clear();
        _pendingDeleteCount = 0;
    }

    /// <summary>Asks the consumer to retry pending deletes; only enqueued when there is something to retry.</summary>
    private void RequestDeleteRetryIfPending()
    {
        if (_pendingDeleteCount > 0)
        {
            _channel.TryRequestDeleteRetry();
        }
    }

    private async Task FlushAsync(List<ServerHistorySample> batch, CancellationToken cancellationToken)
    {
        if (batch.Count == 0)
        {
            return;
        }

        await _store.WriteAsync(batch.ToArray(), cancellationToken).ConfigureAwait(false);
        batch.Clear();
    }

    private async Task RetentionLoopAsync(CancellationToken cancellationToken)
    {
        var nextRunUtc = _timeProvider.GetUtcNow();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var now = _timeProvider.GetUtcNow();
                if (now < nextRunUtc)
                {
                    await Task.Delay(nextRunUtc - now, _timeProvider, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                // Set the next absolute due time before invoking the store. A test or system clock
                // advance during the call is therefore observed by the next loop and cannot be lost.
                nextRunUtc = now + RetentionInterval;
                if (_store.IsAvailable && _options.RetentionPeriod > TimeSpan.Zero)
                {
                    var cutoff = now - _options.RetentionPeriod;
                    var removed = await _store.DeleteOlderThanAsync(cutoff, cancellationToken).ConfigureAwait(false);
                    if (removed > 0)
                    {
                        _logger.LogInformation("History retention removed {Count} sample(s) older than {Cutoff:o}.", removed, cutoff);
                    }
                }

                RequestDeleteRetryIfPending();

            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception exception)
        {
            _logger.LogError("History retention loop ended unexpectedly. Type: {Type}.", exception.GetType().Name);
        }
    }

    private async Task InitializationRecoveryLoopAsync(
        DateTimeOffset nextAttemptUtc,
        CancellationToken cancellationToken)
    {
        var delay = InitialRecoveryDelay;
        try
        {
            while (!_store.IsAvailable && _store.CanRetryInitialization)
            {
                var now = _timeProvider.GetUtcNow();
                if (now < nextAttemptUtc)
                {
                    await Task.Delay(nextAttemptUtc - now, _timeProvider, cancellationToken).ConfigureAwait(false);
                }

                await _store.InitializeAsync(cancellationToken).ConfigureAwait(false);
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaximumRecoveryDelay.Ticks));
                nextAttemptUtc = _timeProvider.GetUtcNow() + delay;
                if (_store.IsAvailable)
                {
                    RequestDeleteRetryIfPending();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception exception)
        {
            _logger.LogError(
                "History initialization recovery loop ended unexpectedly. Type: {Type}.",
                exception.GetType().Name);
        }
    }
}
