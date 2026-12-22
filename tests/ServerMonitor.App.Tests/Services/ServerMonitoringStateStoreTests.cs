using ServerMonitor.App.Services;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Monitoring;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// Covers the transient per-server monitoring-state store the engine writes and the UI
/// observes. It never persists; unknown servers read as a fresh <c>Initial</c> state.
/// </summary>
public sealed class ServerMonitoringStateStoreTests
{
    [Fact]
    public void Get_UnknownServer_ReturnsInitialState()
    {
        var store = new ServerMonitoringStateStore();
        var id = Guid.NewGuid();

        var state = store.Get(id);

        Assert.Equal(id, state.ServerId);
        Assert.Equal(ServerHealth.Unknown, state.Health);
        Assert.False(state.IsRefreshing);
        Assert.Null(state.LastSuccessAt);
        Assert.False(state.HasEverSucceeded);
    }

    [Fact]
    public void Set_StoresStateRetrievableById()
    {
        var store = new ServerMonitoringStateStore();
        var id = Guid.NewGuid();
        var state = ServerMonitoringState.Initial(id) with { Health = ServerHealth.Healthy };

        store.Set(state);

        Assert.Same(state, store.Get(id));
        Assert.True(store.TryGet(id, out var explicitState));
        Assert.Same(state, explicitState);
    }

    [Fact]
    public void TryGet_UnknownServer_DoesNotCreateSyntheticState()
    {
        var store = new ServerMonitoringStateStore();

        Assert.False(store.TryGet(Guid.NewGuid(), out _));
        Assert.Empty(store.GetAll());
    }

    [Fact]
    public void Set_RaisesStateChangedWithServerId()
    {
        var store = new ServerMonitoringStateStore();
        var id = Guid.NewGuid();
        Guid? raised = null;
        store.StateChanged += (_, changedId) => raised = changedId;

        store.Set(ServerMonitoringState.Initial(id));

        Assert.Equal(id, raised);
    }

    [Fact]
    public void Set_Null_Throws()
    {
        var store = new ServerMonitoringStateStore();

        Assert.Throws<ArgumentNullException>(() => store.Set(null!));
    }

    [Fact]
    public void GetAll_ReturnsOnlyExplicitlySetStates()
    {
        var store = new ServerMonitoringStateStore();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        store.Set(ServerMonitoringState.Initial(first));
        store.Set(ServerMonitoringState.Initial(second));

        var all = store.GetAll();

        Assert.Equal(2, all.Count);
        Assert.Contains(all, state => state.ServerId == first);
        Assert.Contains(all, state => state.ServerId == second);
    }

    [Fact]
    public void Remove_ExistingServer_ClearsStateAndRaisesChanged()
    {
        var store = new ServerMonitoringStateStore();
        var id = Guid.NewGuid();
        store.Set(ServerMonitoringState.Initial(id) with { Health = ServerHealth.Critical });
        Guid? raised = null;
        store.StateChanged += (_, changedId) => raised = changedId;

        store.Remove(id);

        Assert.Equal(id, raised);
        Assert.Empty(store.GetAll());
        // Reading a removed server falls back to a fresh Initial state.
        Assert.Equal(ServerHealth.Unknown, store.Get(id).Health);
    }

    [Fact]
    public void Remove_UnknownServer_DoesNotRaiseChanged()
    {
        var store = new ServerMonitoringStateStore();
        var raisedCount = 0;
        store.StateChanged += (_, _) => raisedCount++;

        store.Remove(Guid.NewGuid());

        Assert.Equal(0, raisedCount);
    }

    // SVA-17: write generations. A collection writes through TryUpdate with the generation it started with; a
    // removal retires it, so a write that lands after the removal is dropped instead of bringing the state back.

    [Fact]
    public void TryUpdate_CurrentGeneration_WritesAndRaisesChanged()
    {
        var store = new ServerMonitoringStateStore();
        var id = Guid.NewGuid();
        var generation = store.Claim(ServerMonitoringState.Initial(id));
        var raised = 0;
        store.StateChanged += (_, _) => raised++;

        var applied = store.TryUpdate(
            id, generation, state => state with { Health = ServerHealth.Healthy }, out var previous, out var next);

        Assert.True(applied);
        Assert.Equal(ServerHealth.Unknown, previous.Health);
        Assert.Equal(ServerHealth.Healthy, next.Health);
        Assert.Same(next, store.Get(id));
        Assert.Equal(1, raised);
    }

    [Fact]
    public void TryUpdate_RemovedBefore_WritesNothing()
    {
        var store = new ServerMonitoringStateStore();
        var id = Guid.NewGuid();
        var generation = store.Claim(ServerMonitoringState.Initial(id));
        store.Remove(id);
        var raised = 0;
        store.StateChanged += (_, _) => raised++;
        var called = false;

        var applied = store.TryUpdate(id, generation, state => { called = true; return state; }, out _, out _);

        Assert.False(applied);
        Assert.False(called);
        Assert.False(store.TryGet(id, out _));
        Assert.Equal(0, raised);
    }

    [Fact]
    public async Task TryUpdate_RemovedDuringUpdate_RemovalWaitsAndWins()
    {
        var store = new ServerMonitoringStateStore();
        var id = Guid.NewGuid();
        var generation = store.Claim(ServerMonitoringState.Initial(id));
        Task? removal = null;
        var order = new List<string>();
        store.StateChanged += (_, _) => { lock (order) { order.Add(store.TryGet(id, out _) ? "write" : "remove"); } };

        var applied = store.TryUpdate(
            id,
            generation,
            state =>
            {
                // Between the read and the write: the removal must not slip in before the write.
                removal = Task.Run(() => store.Remove(id));
                Assert.False(removal.Wait(TimeSpan.FromMilliseconds(50)));
                return state with { Health = ServerHealth.Healthy };
            },
            out _,
            out _);
        await removal!.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(applied);
        Assert.False(store.TryGet(id, out _));
        Assert.False(store.TryUpdate(id, generation, state => state with { Health = ServerHealth.Critical }, out _, out _));
        Assert.False(store.TryGet(id, out _));
        Assert.Equal("remove", order[^1]);
    }

    [Fact]
    public void TryUpdate_RemovedAfter_LaterWritesAreDropped()
    {
        var store = new ServerMonitoringStateStore();
        var id = Guid.NewGuid();
        var generation = store.Claim(ServerMonitoringState.Initial(id));
        Assert.True(store.TryUpdate(id, generation, state => state with { IsRefreshing = true }, out _, out _));

        store.Remove(id);

        Assert.False(store.TryUpdate(id, generation, state => state with { IsRefreshing = false }, out _, out _));
        Assert.False(store.TryGet(id, out _));
    }

    [Fact]
    public void TryUpdate_SameState_WritesAndAnnouncesNothing()
    {
        var store = new ServerMonitoringStateStore();
        var id = Guid.NewGuid();
        var generation = store.Claim(ServerMonitoringState.Initial(id));
        var raised = 0;
        store.StateChanged += (_, _) => raised++;

        Assert.True(store.TryUpdate(id, generation, state => state, out _, out _));

        Assert.Equal(0, raised);
    }

    [Fact]
    public void Claim_RetiresThePreviousGeneration()
    {
        var store = new ServerMonitoringStateStore();
        var id = Guid.NewGuid();
        var first = store.Claim(ServerMonitoringState.Initial(id));
        var second = store.Claim(ServerMonitoringState.Initial(id));

        Assert.NotEqual(first, second);
        Assert.False(store.TryUpdate(id, first, state => state with { Health = ServerHealth.Critical }, out _, out _));
        Assert.Equal(ServerHealth.Unknown, store.Get(id).Health);
        Assert.True(store.TryUpdate(id, second, state => state with { Health = ServerHealth.Healthy }, out _, out _));
    }

    [Fact]
    public void Acquire_KeepsTheCurrentGenerationAndStoresNoState()
    {
        var store = new ServerMonitoringStateStore();
        var id = Guid.NewGuid();
        var claimed = store.Claim(ServerMonitoringState.Initial(id));
        var other = Guid.NewGuid();

        Assert.Equal(claimed, store.Acquire(id));
        Assert.Equal(store.Acquire(other), store.Acquire(other));
        Assert.False(store.TryGet(other, out _));
    }

    [Fact]
    public void RetainOnly_SweepsStatesAndGenerationsOfOtherServers()
    {
        var store = new ServerMonitoringStateStore();
        var kept = Guid.NewGuid();
        var gone = Guid.NewGuid();
        var acquiredOnly = Guid.NewGuid();
        store.Claim(ServerMonitoringState.Initial(kept));
        var goneGeneration = store.Claim(ServerMonitoringState.Initial(gone));
        var acquiredGeneration = store.Acquire(acquiredOnly);
        var raised = new List<Guid>();
        store.StateChanged += (_, id) => raised.Add(id);

        store.RetainOnly(new HashSet<Guid> { kept });

        Assert.True(store.TryGet(kept, out _));
        Assert.False(store.TryGet(gone, out _));
        Assert.Equal([gone], raised);
        Assert.False(store.TryUpdate(gone, goneGeneration, state => state with { IsRefreshing = true }, out _, out _));
        Assert.False(store.TryUpdate(acquiredOnly, acquiredGeneration, state => state with { IsRefreshing = true }, out _, out _));
        Assert.Equal(1, store.GenerationCountForTests);
    }

    [Fact]
    public void StateChanged_IsRaisedAfterTheWriteLockIsReleased()
    {
        var store = new ServerMonitoringStateStore();
        var id = Guid.NewGuid();
        var generation = store.Claim(ServerMonitoringState.Initial(id));
        var removedFromHandler = false;
        store.StateChanged += (_, _) =>
        {
            // Another thread can write from inside the handler: it would deadlock if the lock were still held.
            removedFromHandler = Task.Run(() => store.Remove(id)).Wait(TimeSpan.FromSeconds(30));
        };

        store.TryUpdate(id, generation, state => state with { Health = ServerHealth.Healthy }, out _, out _);

        Assert.True(removedFromHandler);
        Assert.False(store.TryGet(id, out _));
    }
}
