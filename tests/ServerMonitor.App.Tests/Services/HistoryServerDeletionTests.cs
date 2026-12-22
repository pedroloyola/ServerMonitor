using Microsoft.Extensions.Logging.Abstractions;
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Fakes;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.History;
using ServerMonitor.Infrastructure.Persistence;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// SVA-18: removing a server deletes its built-in history through the single writer's FIFO. Every wait is released
/// by an event (a store call, a barrier completing, a worker arming its timer); the bound is a deadlock guard only.
/// </summary>
public sealed class HistoryServerDeletionTests
{
    private static readonly TimeSpan DeadlockGuard = TimeSpan.FromSeconds(30);

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static ServerHistorySample Sample(Guid id, int second) => new()
    {
        ServerId = id,
        CapturedAtUtc = Now + TimeSpan.FromSeconds(second),
        Health = ServerHealth.Healthy,
        CpuPercent = 10
    };

    private static (HistoryWriterService Writer, HistorySampleChannel Channel, FakeServerHistoryStore Store, TimerRecordingTimeProvider Time) New()
    {
        var channel = new HistorySampleChannel();
        var store = new FakeServerHistoryStore();
        var time = new TimerRecordingTimeProvider();
        time.SetUtcNow(Now);
        var options = new HistoryStorageOptions { DatabasePath = "unused.db", RetentionPeriod = TimeSpan.FromDays(30) };
        return (new HistoryWriterService(channel, store, options, NullLogger<HistoryWriterService>.Instance, time), channel, store, time);
    }

    /// <summary>Starts the writer and waits until its startup retention run is over (parked on the daily timer). That
    /// run also retries pending deletes, so a test that starts a delete earlier would race it.</summary>
    private static async Task StartParkedAsync(HistoryWriterService writer, TimerRecordingTimeProvider time)
    {
        await writer.StartAsync(CancellationToken.None);
        await time.TimerCreatedAsync(TimeSpan.FromHours(24)).WaitAsync(DeadlockGuard);
    }

    /// <summary>Rule 2: samples accepted before the delete are deleted too; another server's rows stay.</summary>
    [Fact]
    public async Task Delete_IsOrderedAfterAcceptedSamples_AndTouchesOnlyThatServer()
    {
        var (writer, channel, store, time) = New();
        var removed = Guid.NewGuid();
        var kept = Guid.NewGuid();
        Assert.True(channel.TryWrite(Sample(removed, 0)));
        Assert.True(channel.TryWrite(Sample(kept, 0)));
        Assert.True(channel.TryWrite(Sample(removed, 1)));

        var delete = writer.DeleteServerAsync(removed);
        await StartParkedAsync(writer, time);
        try
        {
            Assert.True(await delete.WaitAsync(DeadlockGuard));
            Assert.Equal([removed], store.DeleteCalls);
            Assert.Equal([kept], store.Written.Select(sample => sample.ServerId));
        }
        finally
        {
            await writer.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>Rule 2: samples already written in an earlier batch are deleted by the store's delete.</summary>
    [Fact]
    public async Task Delete_RemovesRowsWrittenBeforeTheRequest()
    {
        var (writer, channel, store, time) = New();
        var removed = Guid.NewGuid();
        await StartParkedAsync(writer, time);
        try
        {
            Assert.True(channel.TryWrite(Sample(removed, 0)));
            await store.WaitForWrittenCountAsync(1).WaitAsync(DeadlockGuard);

            Assert.True(await writer.DeleteServerAsync(removed).WaitAsync(DeadlockGuard));
            Assert.Empty(store.Written);
        }
        finally
        {
            await writer.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>Rule 2: a refresh still in flight when the server was removed can no longer write rows for it.</summary>
    [Fact]
    public async Task ALateSample_AfterTheDelete_IsDropped()
    {
        var (writer, channel, store, time) = New();
        var removed = Guid.NewGuid();
        var kept = Guid.NewGuid();
        await StartParkedAsync(writer, time);
        try
        {
            Assert.True(await writer.DeleteServerAsync(removed).WaitAsync(DeadlockGuard));

            Assert.True(channel.TryWrite(Sample(removed, 5)));
            Assert.True(channel.TryWrite(Sample(kept, 5)));
            // Same FIFO: once the later sample of the kept server is written, the removed one has been seen.
            await store.WaitForWrittenCountAsync(1).WaitAsync(DeadlockGuard);
            Assert.DoesNotContain(store.Written, sample => sample.ServerId == removed);
        }
        finally
        {
            await writer.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>Rules 2 and 3: an unavailable store still marks the server, so late samples add no rows while the
    /// delete is pending; once the store recovers the delete is retried and succeeds.</summary>
    [Fact]
    public async Task UnavailableStore_MarksTheServer_AndRetriesAfterRecovery()
    {
        var (writer, channel, store, time) = New();
        store.Available = false;
        store.CanRetryInitialization = true;
        store.BecomeAvailableOnInitializeCount = 2;
        var removed = Guid.NewGuid();
        var kept = Guid.NewGuid();
        await StartParkedAsync(writer, time);
        try
        {
            Assert.False(await writer.DeleteServerAsync(removed).WaitAsync(DeadlockGuard));
            Assert.Equal([removed], store.DeleteCalls);

            Assert.True(channel.TryWrite(Sample(removed, 5)));
            Assert.True(channel.TryWrite(Sample(kept, 5)));
            await store.WaitForWrittenCountAsync(1).WaitAsync(DeadlockGuard);
            Assert.Equal([kept], store.Written.Select(sample => sample.ServerId));

            await time.TimerCreatedAsync(TimeSpan.FromSeconds(5)).WaitAsync(DeadlockGuard);
            time.Advance(TimeSpan.FromSeconds(5));
            await store.WaitForDeleteCallsAsync(2).WaitAsync(DeadlockGuard);
            Assert.Equal([removed, removed], store.DeleteCalls);
        }
        finally
        {
            await writer.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>Rule 3: a failed delete stays pending and is retried at the daily retention run.</summary>
    [Fact]
    public async Task FailedDelete_IsRetriedAtTheNextRetentionRun()
    {
        var (writer, _, store, time) = New();
        var attempts = 0;
        store.DeleteServerResult = _ => ++attempts > 1;
        var removed = Guid.NewGuid();
        await StartParkedAsync(writer, time);
        try
        {
            Assert.False(await writer.DeleteServerAsync(removed).WaitAsync(DeadlockGuard));

            time.Advance(TimeSpan.FromHours(24));
            await store.WaitForDeleteCallsAsync(2).WaitAsync(DeadlockGuard);
            Assert.Equal(2, attempts);
        }
        finally
        {
            await writer.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>Rule 3: a store that throws on the delete never surfaces an exception; the server stays marked.</summary>
    [Fact]
    public async Task ThrowingDelete_ReportsFalse_AndStillDropsLateSamples()
    {
        var (writer, channel, store, time) = New();
        store.DeleteServerThrows = new InvalidOperationException("synthetic");
        var removed = Guid.NewGuid();
        var kept = Guid.NewGuid();
        await StartParkedAsync(writer, time);
        try
        {
            Assert.False(await writer.DeleteServerAsync(removed).WaitAsync(DeadlockGuard));

            Assert.True(channel.TryWrite(Sample(removed, 5)));
            Assert.True(channel.TryWrite(Sample(kept, 5)));
            await store.WaitForWrittenCountAsync(1).WaitAsync(DeadlockGuard);
            Assert.Equal([kept], store.Written.Select(sample => sample.ServerId));
        }
        finally
        {
            await writer.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>A successful Clear deleted every row, so a delete pending before it is not retried afterwards.</summary>
    [Fact]
    public async Task SuccessfulClear_ResolvesPendingDeletes()
    {
        var (writer, _, store, time) = New();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        store.DeleteServerResult = id => id != first;
        await StartParkedAsync(writer, time);
        try
        {
            Assert.False(await writer.DeleteServerAsync(first).WaitAsync(DeadlockGuard));
            Assert.True(await writer.ClearAsync().WaitAsync(DeadlockGuard));

            // A later removal retries every pending delete first: the first server is no longer among them.
            Assert.True(await writer.DeleteServerAsync(second).WaitAsync(DeadlockGuard));
            Assert.Equal([first, second], store.DeleteCalls);
        }
        finally
        {
            await writer.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task SuccessfulReset_ResolvesPendingDeletes()
    {
        var (writer, _, store, time) = New();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        store.DeleteServerResult = id => id != first;
        await StartParkedAsync(writer, time);
        try
        {
            Assert.False(await writer.DeleteServerAsync(first).WaitAsync(DeadlockGuard));
            Assert.True(await writer.ResetAsync().WaitAsync(DeadlockGuard));

            Assert.True(await writer.DeleteServerAsync(second).WaitAsync(DeadlockGuard));
            Assert.Equal([first, second], store.DeleteCalls);
        }
        finally
        {
            await writer.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>A failed Clear deletes nothing, so the pending delete is still retried.</summary>
    [Fact]
    public async Task FailedClear_KeepsPendingDeletes()
    {
        var (writer, _, store, time) = New();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var firstAttempts = 0;
        store.DeleteServerResult = id => id != first || ++firstAttempts > 1;
        store.ClearSucceeds = false;
        await StartParkedAsync(writer, time);
        try
        {
            Assert.False(await writer.DeleteServerAsync(first).WaitAsync(DeadlockGuard));
            Assert.False(await writer.ClearAsync().WaitAsync(DeadlockGuard));

            Assert.True(await writer.DeleteServerAsync(second).WaitAsync(DeadlockGuard));
            Assert.Equal([first, first, second], store.DeleteCalls);
        }
        finally
        {
            await writer.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>Note 3: remove, then exit at once. The queued delete runs in the StopAsync drain.</summary>
    [Fact]
    public async Task RemoveThenExitAtOnce_TheDeleteRunsInTheDrain()
    {
        var (writer, channel, store, time) = New();
        var removed = Guid.NewGuid();
        await StartParkedAsync(writer, time);
        Assert.True(channel.TryWrite(Sample(removed, 0)));

        var delete = writer.DeleteServerAsync(removed);
        await writer.StopAsync(CancellationToken.None);

        Assert.True(await delete.WaitAsync(DeadlockGuard));
        Assert.Equal([removed], store.DeleteCalls);
        Assert.Empty(store.Written);
    }

    /// <summary>Note 3: when the drain cannot finish (a write stuck in the database), StopAsync still returns and the
    /// delete reports false without throwing; retention removes the rows later.</summary>
    [Fact]
    public async Task DrainThatCannotFinish_ReportsFalse_WithoutThrowing()
    {
        var (writer, channel, store, time) = New();
        var blocker = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        store.WriteBlocker = blocker;
        var removed = Guid.NewGuid();
        await StartParkedAsync(writer, time);
        Assert.True(channel.TryWrite(Sample(Guid.NewGuid(), 0)));
        await store.WriteEntered.Task.WaitAsync(DeadlockGuard);
        var delete = writer.DeleteServerAsync(removed);

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await writer.StopAsync(cancelled.Token);

        Assert.False(await delete.WaitAsync(DeadlockGuard));
        Assert.Empty(store.DeleteCalls);
        blocker.TrySetResult(true);
    }

    /// <summary>Note 4: a request the queue refuses (already completed) returns false and never throws.</summary>
    [Fact]
    public async Task ARequestAfterShutdown_ReturnsFalse_WithoutThrowing()
    {
        var (writer, _, store, time) = New();
        await StartParkedAsync(writer, time);
        await writer.StopAsync(CancellationToken.None);

        Assert.False(await writer.DeleteServerAsync(Guid.NewGuid()).WaitAsync(DeadlockGuard));
        Assert.Empty(store.DeleteCalls);
    }

    /// <summary>The removal seam the dashboard calls: it never throws, whatever the writer does.</summary>
    [Fact]
    public void Removal_NeverThrows_WhenTheRequestThrows()
    {
        var forgotten = new List<Guid>();
        var removal = new ServerHistoryRemoval(
            _ => throw new InvalidOperationException("synthetic"),
            forgotten.Add,
            NullLogger<ServerHistoryRemoval>.Instance);

        removal.ServerRemoved(Guid.NewGuid());

        Assert.Empty(forgotten);
    }

    [Fact]
    public async Task Removal_ObservesAFaultedRequest_AndForgetsTheCadence()
    {
        var forgotten = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var removal = new ServerHistoryRemoval(
            _ => Task.FromException<bool>(new InvalidOperationException("synthetic")),
            id => forgotten.TrySetResult(id),
            NullLogger<ServerHistoryRemoval>.Instance);
        var id = Guid.NewGuid();

        removal.ServerRemoved(id);

        Assert.Equal(id, await forgotten.Task.WaitAsync(DeadlockGuard));
    }

    /// <summary>Through the real writer: the request is in the queue when ServerRemoved returns, so an immediate exit
    /// still deletes the rows.</summary>
    [Fact]
    public async Task Removal_IsQueuedBeforeItReturns()
    {
        var (writer, channel, store, time) = New();
        var recorder = new HistoryRecorder(channel, NullLogger<HistoryRecorder>.Instance);
        var removal = new ServerHistoryRemoval(writer, recorder, NullLogger<ServerHistoryRemoval>.Instance);
        var removed = Guid.NewGuid();
        await StartParkedAsync(writer, time);

        removal.ServerRemoved(removed);
        await writer.StopAsync(CancellationToken.None);

        Assert.Equal([removed], store.DeleteCalls);
    }
}
