using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Fakes;
using ServerMonitor.Core.Alerts;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Monitoring;

namespace ServerMonitor.App.Tests.Services;

public sealed class ServerAlertCoordinatorTests
{
    /// <summary>
    /// Deadlock guard only. Every wait in this class is released by an event the coordinator raises (a delivery, a
    /// flush barrier through its intent queue, a callback entering), and the coordinator's own clock is a
    /// FakeTimeProvider, so a working coordinator never reaches this bound however slow the runner. Short bounds used
    /// as latency expectations (2 s) failed on CI while the delivery worker was merely waiting for the thread pool
    /// (runs 37057158486, 37069001488).
    /// </summary>
    private static readonly TimeSpan DeadlockGuard = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(ServerHealth.Healthy)]
    [InlineData(ServerHealth.Warning)]
    [InlineData(ServerHealth.Critical)]
    [InlineData(ServerHealth.Offline)]
    [InlineData(ServerHealth.Unknown)]
    public async Task InitialObservation_EstablishesBaselineWithoutNotification(ServerHealth health)
    {
        await using var harness = await Harness.CreateAsync();

        harness.SetHealth(health);
        await harness.SettleAsync();

        Assert.Empty(harness.Notifications.Items);
    }

    [Theory]
    [InlineData(ServerHealth.Healthy, ServerHealth.Warning, ServerAlertCategory.Warning)]
    [InlineData(ServerHealth.Healthy, ServerHealth.Critical, ServerAlertCategory.Critical)]
    [InlineData(ServerHealth.Warning, ServerHealth.Critical, ServerAlertCategory.Critical)]
    [InlineData(ServerHealth.Healthy, ServerHealth.Offline, ServerAlertCategory.Offline)]
    [InlineData(ServerHealth.Warning, ServerHealth.Offline, ServerAlertCategory.Offline)]
    [InlineData(ServerHealth.Critical, ServerHealth.Offline, ServerAlertCategory.Offline)]
    [InlineData(ServerHealth.Offline, ServerHealth.Healthy, ServerAlertCategory.Recovery)]
    [InlineData(ServerHealth.Offline, ServerHealth.Warning, ServerAlertCategory.Recovery)]
    [InlineData(ServerHealth.Offline, ServerHealth.Critical, ServerAlertCategory.Recovery)]
    [InlineData(ServerHealth.Warning, ServerHealth.Healthy, ServerAlertCategory.Recovery)]
    [InlineData(ServerHealth.Critical, ServerHealth.Healthy, ServerAlertCategory.Recovery)]
    public async Task Transition_SendsExactlyExpectedNotification(
        ServerHealth initial,
        ServerHealth current,
        ServerAlertCategory expected)
    {
        await using var harness = await Harness.CreateAsync(initial);

        harness.SetHealth(current);
        await harness.WaitForNotificationsAsync(1);

        var notification = Assert.Single(harness.Notifications.Items);
        Assert.Equal(expected, notification.Category);
        Assert.Equal(harness.Server.Id, notification.ServerId);
        Assert.DoesNotContain(harness.Server.Host, notification.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CriticalToWarning_IsSilent()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Critical);

        harness.SetHealth(ServerHealth.Warning);
        await harness.SettleAsync();

        Assert.Empty(harness.Notifications.Items);
    }

    [Theory]
    [InlineData(ServerHealth.Warning)]
    [InlineData(ServerHealth.Critical)]
    [InlineData(ServerHealth.Offline)]
    public async Task RepeatedHealthAcrossTwentyCycles_IsDeduplicated(ServerHealth health)
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        harness.SetHealth(health);
        await harness.WaitForNotificationsAsync(1);

        for (var cycle = 0; cycle < 20; cycle++)
        {
            harness.SetHealth(health, isRefreshing: cycle % 2 == 0);
        }

        await harness.SettleAsync();
        Assert.Single(harness.Notifications.Items);
    }

    [Fact]
    public async Task SameCategoryInsideCooldown_IsSuppressed_AndExactBoundaryIsAllowed()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        harness.SetHealth(ServerHealth.Warning);
        await harness.WaitForNotificationsAsync(1);
        harness.SetHealth(ServerHealth.Healthy);
        await harness.WaitForNotificationsAsync(2);

        harness.SetHealth(ServerHealth.Warning);
        await harness.SettleAsync();
        Assert.Single(harness.Notifications.Items, item => item.Category == ServerAlertCategory.Warning);

        harness.Time.Advance(ServerAlertCoordinator.DefaultCooldown);
        harness.SetHealth(ServerHealth.Healthy);
        await harness.WaitForNotificationsAsync(3);
        harness.SetHealth(ServerHealth.Warning);
        await harness.WaitForNotificationsAsync(4);

        Assert.Equal(2, harness.Notifications.Items.Count(item => item.Category == ServerAlertCategory.Warning));
    }

    /// <summary>
    /// UI.12 C-E2 (Cortex UI.12A, P2). A delivery that reached nothing (not registered, OS setting off, platform threw)
    /// used to reserve the cooldown and log "Sent" - against the coordinator's own rule that a failed delivery must not
    /// suppress the next real transition. Now only a delivered notification reserves it.
    /// </summary>
    [Fact]
    public async Task AFailedDelivery_ReservesNoCooldown_SoTheNextTransitionNotifies()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        harness.Notifications.Delivers = false;
        harness.SetHealth(ServerHealth.Warning);
        await harness.WaitForNotificationsAsync(1);  // attempted, not delivered
        harness.SetHealth(ServerHealth.Healthy);
        await harness.WaitForNotificationsAsync(2);

        harness.Notifications.Delivers = true;
        harness.SetHealth(ServerHealth.Warning);     // same category, same instant: inside the cooldown window
        await harness.WaitForNotificationsAsync(3);

        Assert.Equal(2, harness.Notifications.Items.Count(item => item.Category == ServerAlertCategory.Warning));

        // ...and a DELIVERED one still arms it as before.
        harness.SetHealth(ServerHealth.Healthy);
        await harness.WaitForNotificationsAsync(4);
        harness.SetHealth(ServerHealth.Warning);
        await harness.SettleAsync();
        Assert.Equal(2, harness.Notifications.Items.Count(item => item.Category == ServerAlertCategory.Warning));
    }

    [Fact]
    public async Task HigherSeverityCategories_BypassOtherCategoryCooldowns()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);

        harness.SetHealth(ServerHealth.Warning);
        await harness.WaitForNotificationsAsync(1);
        harness.SetHealth(ServerHealth.Critical);
        await harness.WaitForNotificationsAsync(2);
        harness.SetHealth(ServerHealth.Offline);
        await harness.WaitForNotificationsAsync(3);

        Assert.Equal(
            [ServerAlertCategory.Warning, ServerAlertCategory.Critical, ServerAlertCategory.Offline],
            harness.Notifications.Items.Select(item => item.Category));
    }

    [Fact]
    public async Task CriticalEscalation_BypassesEarlierCriticalCategoryCooldown()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        harness.SetHealth(ServerHealth.Critical);
        await harness.WaitForNotificationsAsync(1);
        harness.SetHealth(ServerHealth.Warning);
        harness.SetHealth(ServerHealth.Critical);
        await harness.WaitForNotificationsAsync(2);

        Assert.Equal(
            2,
            harness.Notifications.Items.Count(item => item.Category == ServerAlertCategory.Critical));
    }

    [Fact]
    public async Task NewOfflineOutage_BypassesEarlierOfflineCategoryCooldown()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        harness.SetHealth(ServerHealth.Offline);
        await harness.WaitForNotificationsAsync(1);
        harness.SetHealth(ServerHealth.Healthy);
        await harness.WaitForNotificationsAsync(2);
        harness.SetHealth(ServerHealth.Offline);
        await harness.WaitForNotificationsAsync(3);

        Assert.Equal(
            2,
            harness.Notifications.Items.Count(item => item.Category == ServerAlertCategory.Offline));
    }

    [Fact]
    public async Task Disabled_TracksBaselineWithoutCalls_AndReenableDoesNotReplay()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        harness.Settings.SetNotificationsEnabled(false);

        harness.SetHealth(ServerHealth.Warning);
        harness.Settings.SetNotificationsEnabled(true);
        await harness.SettleAsync();
        Assert.Empty(harness.Notifications.Items);

        harness.SetHealth(ServerHealth.Critical);
        await harness.WaitForNotificationsAsync(1);

        Assert.Equal(ServerAlertCategory.Critical, Assert.Single(harness.Notifications.Items).Category);
    }

    [Fact]
    public async Task DisableAndReenable_FencesAnIntentAlreadyBeingResolved()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Servers.GetAllOverride = async cancellationToken =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return harness.Servers.Servers.ToList();
        };

        harness.SetHealth(ServerHealth.Warning);
        await entered.Task.WaitAsync(DeadlockGuard);
        harness.Settings.SetNotificationsEnabled(false);
        harness.Settings.SetNotificationsEnabled(true);
        release.TrySetResult();
        await harness.SettleAsync();

        Assert.Empty(harness.Notifications.Items);

        harness.Servers.GetAllOverride = null;
        harness.SetHealth(ServerHealth.Healthy);
        await harness.WaitForNotificationsAsync(1);
        harness.SetHealth(ServerHealth.Warning);
        await harness.WaitForNotificationsAsync(2);

        Assert.Contains(
            harness.Notifications.Items,
            item => item.Category == ServerAlertCategory.Warning);
    }

    [Fact]
    public async Task RemovedServer_ClearsCooldownBeforeSameIdIsObservedAgain()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        harness.SetHealth(ServerHealth.Warning);
        await harness.WaitForNotificationsAsync(1);

        harness.States.Remove(harness.Server.Id);
        harness.States.Set(ServerMonitoringState.Initial(harness.Server.Id) with
        {
            Health = ServerHealth.Healthy
        });
        harness.SetHealth(ServerHealth.Warning);
        await harness.WaitForNotificationsAsync(2);

        Assert.Equal(
            2,
            harness.Notifications.Items.Count(item => item.Category == ServerAlertCategory.Warning));
    }

    /// <summary>
    /// SVA-12 regression guard. The server is removed while its warning is inside the platform boundary; removal clears
    /// the cooldown and retires the server's baseline epoch, so the completed delivery must not write the cooldown back.
    /// Before the epoch fence it did, and the same Id re-added inside the window had its first warning suppressed.
    /// </summary>
    [Fact]
    public async Task RemovedWhileDelivering_SameIdReadded_FirstWarningIsNotSuppressed()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        var gate = new GatedDelivery();
        harness.Notifications.HoldNext(gate);

        harness.SetHealth(ServerHealth.Warning);
        await gate.Entered.Task.WaitAsync(DeadlockGuard);
        harness.States.Remove(harness.Server.Id);  // production removal path; clears the cooldown synchronously
        gate.Release.TrySetResult(true);           // the in-flight warning is delivered after the removal
        await harness.SettleAsync();

        harness.States.Set(ServerMonitoringState.Initial(harness.Server.Id) with
        {
            Health = ServerHealth.Healthy
        });
        harness.SetHealth(ServerHealth.Warning);   // same instant on the fake clock: inside the cooldown window
        await harness.SettleAsync();

        Assert.Equal(
            2,
            harness.Notifications.Items.Count(item => item.Category == ServerAlertCategory.Warning));
    }

    /// <summary>SVA-12: the stale completion must not leak into a different server, nor leave a cooldown behind for
    /// the removed Id.</summary>
    [Fact]
    public async Task RemovedWhileDelivering_DifferentIdAdded_FirstWarningIsDelivered()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        var gate = new GatedDelivery();
        harness.Notifications.HoldNext(gate);

        harness.SetHealth(ServerHealth.Warning);
        await gate.Entered.Task.WaitAsync(DeadlockGuard);
        harness.States.Remove(harness.Server.Id);
        gate.Release.TrySetResult(true);
        await harness.SettleAsync();
        Assert.Equal((0, 0, 0), harness.Coordinator.GetTrackedStateCounts());

        var other = harness.AddServer(ServerHealth.Healthy);
        harness.SetHealth(other.Id, ServerHealth.Warning);  // same instant on the fake clock
        await harness.WaitForNotificationsAsync(2);

        Assert.Equal(other.Id, harness.Notifications.Items[1].ServerId);
        Assert.Equal(ServerAlertCategory.Warning, harness.Notifications.Items[1].Category);
        Assert.Equal((1, 1, 1), harness.Coordinator.GetTrackedStateCounts());  // only the new server's cooldown
    }

    /// <summary>SVA-12: after the in-flight delivery completes post-removal, no per-server state remains.</summary>
    [Fact]
    public async Task RemovedWhileDelivering_CompletionLeavesNoOrphanState()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        var gate = new GatedDelivery();
        harness.Notifications.HoldNext(gate);

        harness.SetHealth(ServerHealth.Warning);
        await gate.Entered.Task.WaitAsync(DeadlockGuard);
        Assert.Equal((1, 1, 0), harness.Coordinator.GetTrackedStateCounts());  // cooldown not reserved yet

        harness.States.Remove(harness.Server.Id);
        Assert.Equal((0, 0, 0), harness.Coordinator.GetTrackedStateCounts());

        gate.Release.TrySetResult(true);
        await harness.SettleAsync();

        Assert.Equal((0, 0, 0), harness.Coordinator.GetTrackedStateCounts());
        Assert.Single(harness.Notifications.Items);  // the in-flight one was still shown; only its cooldown is fenced
    }

    /// <summary>SVA-12: the fence does not weaken normal cooldowns. A held delivery that completes without a removal
    /// still reserves the cooldown, and the next warning inside the window is suppressed.</summary>
    [Fact]
    public async Task NotRemovedWhileDelivering_CooldownIsStillReserved()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        var gate = new GatedDelivery();
        harness.Notifications.HoldNext(gate);

        harness.SetHealth(ServerHealth.Warning);
        await gate.Entered.Task.WaitAsync(DeadlockGuard);
        gate.Release.TrySetResult(true);
        await harness.SettleAsync();
        Assert.Equal((1, 1, 1), harness.Coordinator.GetTrackedStateCounts());

        harness.SetHealth(ServerHealth.Healthy);
        await harness.WaitForNotificationsAsync(2);
        harness.SetHealth(ServerHealth.Warning);  // inside the cooldown window
        await harness.SettleAsync();

        Assert.Single(harness.Notifications.Items, item => item.Category == ServerAlertCategory.Warning);
    }

    /// <summary>SVA-12: priority escalations keep bypassing cooldowns on the race path too.</summary>
    [Fact]
    public async Task RemovedWhileDeliveringOffline_SameIdReadded_OfflineStillNotifies()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        var gate = new GatedDelivery();
        harness.Notifications.HoldNext(gate);

        harness.SetHealth(ServerHealth.Offline);
        await gate.Entered.Task.WaitAsync(DeadlockGuard);
        harness.States.Remove(harness.Server.Id);
        gate.Release.TrySetResult(true);
        await harness.SettleAsync();
        Assert.Equal((0, 0, 0), harness.Coordinator.GetTrackedStateCounts());

        harness.States.Set(ServerMonitoringState.Initial(harness.Server.Id) with { Health = ServerHealth.Healthy });
        harness.SetHealth(ServerHealth.Offline);
        await harness.WaitForNotificationsAsync(2);
        harness.SetHealth(ServerHealth.Healthy);
        await harness.WaitForNotificationsAsync(3);
        harness.SetHealth(ServerHealth.Offline);  // a new outage inside the window still notifies (priority)
        await harness.WaitForNotificationsAsync(4);

        Assert.Equal(3, harness.Notifications.Items.Count(item => item.Category == ServerAlertCategory.Offline));
    }

    /// <summary>
    /// SVA-12 bound: 1,000 add/remove cycles - alternating the same Id and fresh Ids, every 5th with the warning held
    /// inside ShowAsync across the removal - leave no per-server state, and every re-added server's first warning
    /// is delivered (none is suppressed by a stale cooldown).
    /// </summary>
    [Fact]
    public async Task ThousandAddRemoveCycles_IncludingInFlightDeliveries_LeaveStateBounded()
    {
        await using var harness = await Harness.CreateAsync();

        for (var cycle = 0; cycle < 1_000; cycle++)
        {
            var server = cycle % 2 == 0 ? harness.Server : harness.AddServer(initial: null);
            harness.States.Set(ServerMonitoringState.Initial(server.Id) with { Health = ServerHealth.Healthy });
            var gate = cycle % 5 == 0 ? new GatedDelivery() : null;  // alternates same Id / fresh Id
            if (gate is not null)
            {
                harness.Notifications.HoldNext(gate);
            }

            harness.SetHealth(server.Id, ServerHealth.Warning);
            if (gate is not null)
            {
                await gate.Entered.Task.WaitAsync(DeadlockGuard);
                harness.States.Remove(server.Id);
                gate.Release.TrySetResult(true);
                await harness.SettleAsync();
            }
            else
            {
                await harness.WaitForNotificationsAsync(cycle + 1);
                Assert.Equal((1, 1, 1), harness.Coordinator.GetTrackedStateCounts());
                harness.States.Remove(server.Id);
            }

            Assert.Equal((0, 0, 0), harness.Coordinator.GetTrackedStateCounts());
            if (server.Id != harness.Server.Id)
            {
                harness.Servers.Servers.Remove(server);
            }
        }

        await harness.SettleAsync();
        Assert.Equal(1_000, harness.Notifications.Items.Count(item => item.Category == ServerAlertCategory.Warning));
        Assert.Equal((0, 0, 0), harness.Coordinator.GetTrackedStateCounts());
    }

    /// <summary>
    /// SVA-12 ordering: removal landing before the post-ShowAsync reservation (held while resolving the server, or
    /// inside ShowAsync) fences it; removal landing after it (flush barrier = the reservation ran) clears it. In every
    /// order the same Id re-added inside the window notifies and no state is left. Gates only, no timing.
    /// SVA-13: a removal landing while the server is resolved drops that stale warning before it is shown, so only the
    /// re-added server's warning is delivered (1); once inside ShowAsync or later it was already shown (2).
    /// </summary>
    [Theory]
    [InlineData(RemovalPoint.WhileResolvingServer)]
    [InlineData(RemovalPoint.InsideShowAsync)]
    [InlineData(RemovalPoint.AfterCooldownReserved)]
    public async Task RemovalRacingCompletion_InEveryOrder_LeavesNoCooldown(RemovalPoint point)
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        switch (point)
        {
            case RemovalPoint.WhileResolvingServer:
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                harness.Servers.GetAllOverride = async cancellationToken =>
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(cancellationToken);
                    return harness.Servers.Servers.ToList();
                };
                harness.SetHealth(ServerHealth.Warning);
                await entered.Task.WaitAsync(DeadlockGuard);
                harness.States.Remove(harness.Server.Id);
                release.TrySetResult();
                await harness.SettleAsync();
                harness.Servers.GetAllOverride = null;
                break;

            case RemovalPoint.InsideShowAsync:
                var gate = new GatedDelivery();
                harness.Notifications.HoldNext(gate);
                harness.SetHealth(ServerHealth.Warning);
                await gate.Entered.Task.WaitAsync(DeadlockGuard);
                harness.States.Remove(harness.Server.Id);
                gate.Release.TrySetResult(true);
                await harness.SettleAsync();
                break;

            case RemovalPoint.AfterCooldownReserved:
                harness.SetHealth(ServerHealth.Warning);
                await harness.WaitForNotificationsAsync(1);
                Assert.Equal((1, 1, 1), harness.Coordinator.GetTrackedStateCounts());
                harness.States.Remove(harness.Server.Id);
                break;
        }

        Assert.Equal((0, 0, 0), harness.Coordinator.GetTrackedStateCounts());
        harness.States.Set(ServerMonitoringState.Initial(harness.Server.Id) with { Health = ServerHealth.Healthy });
        harness.SetHealth(ServerHealth.Warning);
        await harness.SettleAsync();

        var expected = point == RemovalPoint.WhileResolvingServer ? 1 : 2;
        Assert.Equal(expected, harness.Notifications.Items.Count(item => item.Category == ServerAlertCategory.Warning));
        Assert.Equal((1, 1, 1), harness.Coordinator.GetTrackedStateCounts());  // the delivered one is the re-added server's
    }

    /// <summary>
    /// SVA-13 regression: a warning queued before its server was removed and re-added (same Id) is stale. It must not
    /// be shown for the re-added server, nor reserve its cooldown; the re-added server's own first warning notifies.
    /// </summary>
    [Fact]
    public async Task StaleWarning_ServerRemovedAndReadded_IsNotDelivered()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        var resolving = HoldServerResolution(harness);

        harness.SetHealth(ServerHealth.Warning);  // queued for the original server
        await resolving.Entered.Task.WaitAsync(DeadlockGuard);
        harness.States.Remove(harness.Server.Id);
        harness.States.Set(ServerMonitoringState.Initial(harness.Server.Id) with { Health = ServerHealth.Healthy });
        resolving.Release.TrySetResult();
        await harness.SettleAsync();
        harness.Servers.GetAllOverride = null;

        Assert.Empty(harness.Notifications.Items);
        Assert.Equal((1, 1, 0), harness.Coordinator.GetTrackedStateCounts());  // re-added baseline, no cooldown

        harness.SetHealth(ServerHealth.Warning);  // same instant on the fake clock
        await harness.WaitForNotificationsAsync(1);

        Assert.Equal(ServerAlertCategory.Warning, Assert.Single(harness.Notifications.Items).Category);
    }

    /// <summary>SVA-13: the same stale Recovery is dropped too; it would tell the user a server they just re-added
    /// recovered from a state it was never seen in.</summary>
    [Fact]
    public async Task StaleRecovery_ServerRemovedAndReadded_IsNotDelivered()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Warning);
        var resolving = HoldServerResolution(harness);

        harness.SetHealth(ServerHealth.Healthy);
        await resolving.Entered.Task.WaitAsync(DeadlockGuard);
        harness.States.Remove(harness.Server.Id);
        harness.States.Set(ServerMonitoringState.Initial(harness.Server.Id) with { Health = ServerHealth.Healthy });
        resolving.Release.TrySetResult();
        await harness.SettleAsync();

        Assert.Empty(harness.Notifications.Items);
    }

    /// <summary>
    /// SVA-13 counter-proof: Offline and Critical escalations are never dropped as stale, so removal racing delivery
    /// can't hide an urgent alert. The re-added server's own escalation still notifies after it.
    /// </summary>
    [Theory]
    [InlineData(ServerHealth.Offline, ServerAlertCategory.Offline)]
    [InlineData(ServerHealth.Critical, ServerAlertCategory.Critical)]
    public async Task StalePriorityEscalation_ServerRemovedAndReadded_IsStillDelivered(
        ServerHealth health,
        ServerAlertCategory category)
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        var resolving = HoldServerResolution(harness);

        harness.SetHealth(health);
        await resolving.Entered.Task.WaitAsync(DeadlockGuard);
        harness.States.Remove(harness.Server.Id);
        harness.States.Set(ServerMonitoringState.Initial(harness.Server.Id) with { Health = ServerHealth.Healthy });
        resolving.Release.TrySetResult();
        await harness.WaitForNotificationsAsync(1);
        harness.Servers.GetAllOverride = null;

        Assert.Equal(category, Assert.Single(harness.Notifications.Items).Category);
        Assert.Equal((1, 1, 0), harness.Coordinator.GetTrackedStateCounts());  // the stale one reserves no cooldown

        harness.SetHealth(health);
        await harness.WaitForNotificationsAsync(2);

        Assert.Equal(2, harness.Notifications.Items.Count(item => item.Category == category));
    }

    /// <summary>SVA-13: the fence only drops stale intents. A warning whose server was neither removed nor re-added
    /// while it was resolved is still shown.</summary>
    [Fact]
    public async Task WarningResolvedWithoutRemoval_IsDelivered()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        var resolving = HoldServerResolution(harness);

        harness.SetHealth(ServerHealth.Warning);
        await resolving.Entered.Task.WaitAsync(DeadlockGuard);
        resolving.Release.TrySetResult();
        await harness.WaitForNotificationsAsync(1);

        Assert.Equal(ServerAlertCategory.Warning, Assert.Single(harness.Notifications.Items).Category);
        Assert.Equal((1, 1, 1), harness.Coordinator.GetTrackedStateCounts());
    }

    private static (TaskCompletionSource Entered, TaskCompletionSource Release) HoldServerResolution(Harness harness)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Servers.GetAllOverride = async cancellationToken =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return harness.Servers.Servers.ToList();
        };
        return (entered, release);
    }

    public enum RemovalPoint
    {
        WhileResolvingServer,
        InsideShowAsync,
        AfterCooldownReserved
    }

    [Fact]
    public async Task HiddenConfiguredServer_StillNotifies()
    {
        var server = TestData.LinuxServer() with { IsHidden = true };
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy, server);

        harness.SetHealth(ServerHealth.Offline);
        await harness.WaitForNotificationsAsync(1);

        Assert.Equal(ServerAlertCategory.Offline, Assert.Single(harness.Notifications.Items).Category);
    }

    [Fact]
    public async Task StateForNonConfiguredServer_IsNotDelivered()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        harness.Servers.Servers.Clear();

        harness.SetHealth(ServerHealth.Offline);
        await harness.SettleAsync();

        Assert.Empty(harness.Notifications.Items);
    }

    [Theory]
    [InlineData("normal server", "normal server")]
    [InlineData("M\u00e1quina \ud83d\ude80", "M\u00e1quina \ud83d\ude80")]
    [InlineData("line\r\nname\tend", "line name end")]
    [InlineData("safe\u202Etxt.exe", "safetxt.exe")]
    [InlineData("safe\u206Atxt.exe", "safetxt.exe")]
    public async Task UntrustedServerName_IsSanitizedForPresentation(string name, string expected)
    {
        var server = TestData.LinuxServer() with { Name = name };
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy, server);

        harness.SetHealth(ServerHealth.Offline);
        await harness.WaitForNotificationsAsync(1);

        Assert.Contains(expected, Assert.Single(harness.Notifications.Items).Body, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', harness.Notifications.Items.Single().Body);
        Assert.DoesNotContain('\n', harness.Notifications.Items.Single().Body);
        Assert.DoesNotContain('\t', harness.Notifications.Items.Single().Body);
        Assert.DoesNotContain('\u202E', harness.Notifications.Items.Single().Body);
    }

    [Fact]
    public async Task LongName_IsBoundedWithoutSplittingEmoji()
    {
        var name = string.Concat(Enumerable.Repeat("\ud83d\ude80", NotificationPresentationSanitizer.MaximumTextElements + 20));
        var server = TestData.LinuxServer() with { Name = name };
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy, server);

        harness.SetHealth(ServerHealth.Offline);
        await harness.WaitForNotificationsAsync(1);

        var body = Assert.Single(harness.Notifications.Items).Body;
        Assert.Equal(NotificationPresentationSanitizer.MaximumTextElements, body.Count(character => char.IsHighSurrogate(character)));
        Assert.DoesNotContain('\uFFFD', body);
    }

    [Fact]
    public void IllFormedUtf16Name_UsesSafeFallback()
    {
        var result = NotificationPresentationSanitizer.SanitizeServerName("broken\uD800", "Server");

        Assert.Equal("Server", result);
    }

    [Fact]
    public void AbsurdlyLongName_IsBoundedBeforeUnicodeNormalization()
    {
        var value = new string('a', 1_000_000);

        var result = NotificationPresentationSanitizer.SanitizeServerName(value, "Server");

        Assert.Equal(NotificationPresentationSanitizer.MaximumTextElements, result.Length);
    }

    [Fact]
    public async Task RepeatedStartStop_IsIdempotent_AndStopFencesLaterCallbacks()
    {
        var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        await harness.Coordinator.StartAsync(CancellationToken.None);

        await harness.Coordinator.StopAsync(CancellationToken.None);
        await harness.Coordinator.StopAsync(CancellationToken.None);
        harness.SetHealth(ServerHealth.Offline);

        Assert.Empty(harness.Notifications.Items);
        await harness.DisposeAsync();
    }

    [Fact]
    public async Task BeginShutdown_SynchronouslyFencesTransitionAndPlatformDelivery()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);

        harness.Coordinator.BeginShutdown();
        harness.SetHealth(ServerHealth.Offline);
        await harness.SettleAsync();

        Assert.Empty(harness.Notifications.Items);
        Assert.Equal(1, harness.Notifications.BeginShutdownCount);
    }

    [Fact]
    public async Task StopDuringNotificationCallback_CancelsAndDrainsWorker()
    {
        var server = TestData.LinuxServer();
        var states = new ServerMonitoringStateStore();
        var servers = new FakeServerService();
        servers.Servers.Add(server);
        var settings = new FakeNotificationSettingsService();
        var notifications = new BlockingNotificationService();
        var coordinator = new ServerAlertCoordinator(
            states,
            servers,
            settings,
            notifications,
            new FakeLocalizationService(),
            NullLogger<ServerAlertCoordinator>.Instance);
        states.Set(ServerMonitoringState.Initial(server.Id) with { Health = ServerHealth.Healthy });
        await coordinator.StartAsync(CancellationToken.None);
        states.Set(states.Get(server.Id) with { Health = ServerHealth.Warning });
        await notifications.Entered.Task.WaitAsync(DeadlockGuard);

        await coordinator.StopAsync(CancellationToken.None);

        Assert.True(notifications.Cancelled.Task.IsCompletedSuccessfully);
        await coordinator.DisposeAsync();
    }

    private sealed class Harness : IAsyncDisposable
    {
        private Harness(Server server)
        {
            Server = server;
            Servers.Servers.Add(server);
            Coordinator = new ServerAlertCoordinator(
                States,
                Servers,
                Settings,
                Notifications,
                new FakeLocalizationService(),
                NullLogger<ServerAlertCoordinator>.Instance,
                Time);
        }

        public Server Server { get; }
        public ServerMonitoringStateStore States { get; } = new();
        public FakeServerService Servers { get; } = new();
        public FakeNotificationSettingsService Settings { get; } = new();
        public RecordingNotificationService Notifications { get; } = new();
        public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 8, 25, 12, 0, 0, TimeSpan.Zero));
        public ServerAlertCoordinator Coordinator { get; }

        public static async Task<Harness> CreateAsync(ServerHealth? initial = null, Server? server = null)
        {
            var harness = new Harness(server ?? TestData.LinuxServer());
            if (initial is not null)
            {
                harness.States.Set(ServerMonitoringState.Initial(harness.Server.Id) with { Health = initial.Value });
            }

            await harness.Coordinator.StartAsync(CancellationToken.None);
            return harness;
        }

        public void SetHealth(ServerHealth health, bool isRefreshing = false) =>
            States.Set(States.Get(Server.Id) with { Health = health, IsRefreshing = isRefreshing });

        public void SetHealth(Guid serverId, ServerHealth health) =>
            States.Set(States.Get(serverId) with { Health = health });

        /// <summary>Adds another configured server; with <paramref name="initial"/> its baseline is observed too.</summary>
        public Server AddServer(ServerHealth? initial)
        {
            var server = TestData.LinuxServer();
            Servers.Servers.Add(server);
            if (initial is not null)
            {
                States.Set(ServerMonitoringState.Initial(server.Id) with { Health = initial.Value });
            }

            return server;
        }

        /// <summary>
        /// Barrier: completes once the coordinator has processed every intent queued so far (its FIFO flush seam). An
        /// assertion that something was NOT delivered, or that exactly N were, is only meaningful after it — otherwise
        /// a wrong delivery still in the queue would land after the assertion and the test would pass anyway.
        /// </summary>
        public Task SettleAsync() => Coordinator.FlushAsync().WaitAsync(DeadlockGuard);

        /// <summary>Waits for <paramref name="expected"/> deliveries (signal-driven), then settles, so the count read
        /// next is final rather than a snapshot taken while further deliveries may still be queued.</summary>
        public async Task WaitForNotificationsAsync(int expected)
        {
            await Notifications.WaitForCountAsync(expected);
            await SettleAsync();
        }

        public async ValueTask DisposeAsync() => await Coordinator.DisposeAsync();
    }

    private sealed class FakeNotificationSettingsService : INotificationSettingsService
    {
        public event EventHandler? NotificationsEnabledChanged;

        public bool NotificationsEnabled { get; private set; } = true;

        public void SetNotificationsEnabled(bool enabled)
        {
            if (NotificationsEnabled == enabled)
            {
                return;
            }

            NotificationsEnabled = enabled;
            NotificationsEnabledChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class RecordingNotificationService : IUserNotificationService
    {
        private readonly ConcurrentQueue<UserNotification> _items = new();
        private readonly SemaphoreSlim _calls = new(0);
        private GatedDelivery? _held;

        public IReadOnlyList<UserNotification> Items => _items.ToArray();

        /// <summary>SVA-12: the next call is recorded, then held inside the platform boundary until the test releases it.</summary>
        public void HoldNext(GatedDelivery gate) => _held = gate;

        public int BeginShutdownCount { get; private set; }

        public void BeginShutdown() => BeginShutdownCount++;

        /// <summary>UI.12 C-E2: what the platform boundary reports - false = nothing reached Windows.</summary>
        public bool Delivers { get; set; } = true;

        /// <summary>Every call is recorded (an attempt), delivered or not.</summary>
        public Task<bool> ShowAsync(UserNotification notification, CancellationToken cancellationToken = default)
        {
            _items.Enqueue(notification);
            _calls.Release();
            var held = Interlocked.Exchange(ref _held, null);
            return held is null ? Task.FromResult(Delivers) : held.HoldAsync(cancellationToken);
        }

        /// <summary>Waits for the coordinator's worker to deliver <paramref name="expected"/> notifications; each
        /// wake-up is a delivery signal and the bound is the class's deadlock guard.</summary>
        public async Task WaitForCountAsync(int expected)
        {
            while (_items.Count < expected)
            {
                Assert.True(await _calls.WaitAsync(DeadlockGuard));
            }
        }
    }

    private sealed class GatedDelivery
    {
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completed by the test with the platform result (true = delivered).</summary>
        public TaskCompletionSource<bool> Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<bool> HoldAsync(CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            return Release.Task.WaitAsync(cancellationToken);
        }
    }

    private sealed class BlockingNotificationService : IUserNotificationService
    {
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Cancelled { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<bool> ShowAsync(UserNotification notification, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Cancelled.TrySetResult();
                throw;
            }

            return true;
        }
    }
}
