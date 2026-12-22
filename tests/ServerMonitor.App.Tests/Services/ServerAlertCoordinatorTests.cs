using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Fakes;
using ServerMonitor.Core.Alerts;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Interfaces;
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

    /// <summary>SVA-16: a first reading that is not a problem, or one failed cycle (CF = 0 here), only sets the
    /// baseline. A first Critical, or Offline from the second failure, alerts - see the SVA-16 tests below.</summary>
    [Theory]
    [InlineData(ServerHealth.Healthy)]
    [InlineData(ServerHealth.Warning)]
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
    /// SVA-16 changes the SVA-13 guarantee: a stale Offline or Critical escalation (queued before its server was
    /// removed and re-added) is now dropped like any stale alert. No urgent alert is lost: the re-added server is
    /// monitored again and its own escalation notifies - so the user gets exactly one, not two.
    /// </summary>
    [Theory]
    [InlineData(ServerHealth.Offline, ServerAlertCategory.Offline)]
    [InlineData(ServerHealth.Critical, ServerAlertCategory.Critical)]
    public async Task StalePriorityEscalation_ServerRemovedAndReadded_IsDropped_TheReaddedServerAlertsOnce(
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
        await harness.SettleAsync();
        harness.Servers.GetAllOverride = null;

        Assert.Empty(harness.Notifications.Items);
        Assert.Equal((1, 1, 0), harness.Coordinator.GetTrackedStateCounts());  // the stale one reserves no cooldown
        Assert.Empty(harness.AlertState.Problems);                             // ...and records nothing

        harness.SetHealth(health);
        await harness.WaitForNotificationsAsync(1);

        Assert.Equal(category, Assert.Single(harness.Notifications.Items).Category);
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

    // ---- SVA-16: first known reading, the notified problem and restarts ----------------------------------------------

    /// <summary>SVA-16 rule 1: a first Critical reading alerts once; the same Critical on later cycles does not.</summary>
    [Fact]
    public async Task FirstReading_Critical_AlertsOnce()
    {
        await using var harness = await Harness.CreateAsync();

        harness.Observe(ServerHealth.Critical);
        await harness.WaitForNotificationsAsync(1);
        for (var cycle = 0; cycle < 5; cycle++)
        {
            harness.Observe(ServerHealth.Critical);
        }

        await harness.SettleAsync();
        Assert.Equal(ServerAlertCategory.Critical, Assert.Single(harness.Notifications.Items).Category);
        Assert.Equal(ServerHealth.Critical, Assert.Single(harness.AlertState.Problems).Health);
    }

    /// <summary>SVA-16 rule 1 + Pedro's confirmation: a first Offline reading alerts only on the second consecutive
    /// failure, and only once.</summary>
    [Fact]
    public async Task FirstReading_Offline_AlertsOnTheSecondConsecutiveFailure_Once()
    {
        await using var harness = await Harness.CreateAsync();

        harness.Observe(ServerHealth.Offline);
        await harness.SettleAsync();
        Assert.Empty(harness.Notifications.Items);
        Assert.Empty(harness.AlertState.Problems);

        harness.Observe(ServerHealth.Offline);
        await harness.WaitForNotificationsAsync(1);
        for (var cycle = 0; cycle < 5; cycle++)
        {
            harness.Observe(ServerHealth.Offline);
        }

        await harness.SettleAsync();
        Assert.Equal(ServerAlertCategory.Offline, Assert.Single(harness.Notifications.Items).Category);
        var record = Assert.Single(harness.AlertState.Problems);
        Assert.Equal((harness.Server.Id, ServerHealth.Offline, harness.Time.GetUtcNow()), (record.ServerId, record.Health, record.NotifiedAtUtc));
    }

    /// <summary>Pedro's case: one failed first cycle, then Healthy before the second = no toast at all, no Recovery.</summary>
    [Fact]
    public async Task FirstReading_OfflineOnce_ThenHealthy_IsSilent_NoRecovery()
    {
        await using var harness = await Harness.CreateAsync();

        harness.Observe(ServerHealth.Offline);
        harness.Observe(ServerHealth.Healthy);
        await harness.SettleAsync();

        Assert.Empty(harness.Notifications.Items);
        Assert.Empty(harness.AlertState.Problems);
        Assert.Equal((0, 0), harness.Coordinator.GetProblemCounts());
    }

    /// <summary>SVA-16 rule 4: Unknown to Healthy or Warning stays silent (no new text, no "all fine" toast).</summary>
    [Theory]
    [InlineData(ServerHealth.Healthy)]
    [InlineData(ServerHealth.Warning)]
    public async Task FirstReading_HealthyOrWarning_IsSilent(ServerHealth health)
    {
        await using var harness = await Harness.CreateAsync();

        harness.Observe(ServerHealth.Unknown);
        harness.Observe(health);
        await harness.SettleAsync();

        Assert.Empty(harness.Notifications.Items);
    }

    /// <summary>SVA-16 rule 1, a return from Unknown: Healthy, then Unknown (no data), then Critical alerts.</summary>
    [Fact]
    public async Task ReturnFromUnknown_ToCritical_Alerts()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);

        harness.Observe(ServerHealth.Unknown);
        harness.Observe(ServerHealth.Critical);
        await harness.WaitForNotificationsAsync(1);

        Assert.Equal(ServerAlertCategory.Critical, Assert.Single(harness.Notifications.Items).Category);
    }

    /// <summary>SVA-16 rule 2: the same ongoing problem through an Unknown reading does not alert again.</summary>
    [Theory]
    [InlineData(ServerHealth.Offline)]
    [InlineData(ServerHealth.Critical)]
    public async Task SameProblem_ThroughUnknown_DoesNotAlertAgain(ServerHealth problem)
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        harness.Observe(problem);
        await harness.WaitForNotificationsAsync(1);

        harness.Observe(ServerHealth.Unknown);
        harness.Observe(problem);
        harness.Observe(problem);
        await harness.SettleAsync();

        Assert.Single(harness.Notifications.Items);
    }

    /// <summary>
    /// Pedro's change 1: Critical notified, Healthy closes it, Unknown, Critical again inside the cooldown. That is a
    /// new problem (rule 3) and must alert: the cooldown would drop it and the baseline would then stay Critical.
    /// </summary>
    [Fact]
    public async Task ClosedCritical_ThenUnknown_ThenCriticalInsideTheCooldown_Alerts()
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        harness.Observe(ServerHealth.Critical);
        await harness.WaitForNotificationsAsync(1);
        harness.Observe(ServerHealth.Healthy);
        await harness.WaitForNotificationsAsync(2);  // Recovery
        Assert.Empty(harness.AlertState.Problems);    // Healthy closed it

        harness.Observe(ServerHealth.Unknown);
        harness.Observe(ServerHealth.Critical);       // same instant on the fake clock: inside the Critical cooldown
        await harness.WaitForNotificationsAsync(3);

        Assert.Equal(2, harness.Notifications.Items.Count(item => item.Category == ServerAlertCategory.Critical));
        Assert.Equal(ServerHealth.Critical, Assert.Single(harness.AlertState.Problems).Health);
    }

    /// <summary>SVA-16 rule 2 across a restart: a recorded Offline still down = no toast; then Healthy = one Recovery.</summary>
    [Fact]
    public async Task Restart_RecordedOfflineStillDown_IsSilent_ThenHealthyGivesOneRecovery()
    {
        var first = await Harness.CreateAsync();
        first.Observe(ServerHealth.Offline);
        first.Observe(ServerHealth.Offline);
        await first.WaitForNotificationsAsync(1);

        await using var harness = await first.RestartAsync();
        for (var cycle = 0; cycle < 4; cycle++)
        {
            harness.Observe(ServerHealth.Offline);
        }

        await harness.SettleAsync();
        Assert.Empty(harness.Notifications.Items);

        harness.Observe(ServerHealth.Healthy);
        await harness.WaitForNotificationsAsync(1);

        var recovery = Assert.Single(harness.Notifications.Items);
        Assert.Equal(ServerAlertCategory.Recovery, recovery.Category);
        Assert.Empty(harness.AlertState.Problems);
    }

    [Fact]
    public async Task Restart_RecordedCriticalStillCritical_IsSilent()
    {
        var first = await Harness.CreateAsync();
        first.Observe(ServerHealth.Critical);
        await first.WaitForNotificationsAsync(1);

        await using var harness = await first.RestartAsync();
        harness.Observe(ServerHealth.Critical);
        harness.Observe(ServerHealth.Critical);
        await harness.SettleAsync();

        Assert.Empty(harness.Notifications.Items);
        Assert.Equal(ServerHealth.Critical, Assert.Single(harness.AlertState.Problems).Health);
    }

    /// <summary>SVA-16 rule 2: Offline and Critical are different problems, also across a restart.</summary>
    [Fact]
    public async Task Restart_RecordedOffline_NowCritical_AlertsOnce()
    {
        var first = await Harness.CreateAsync();
        first.Observe(ServerHealth.Offline);
        first.Observe(ServerHealth.Offline);
        await first.WaitForNotificationsAsync(1);

        await using var harness = await first.RestartAsync();
        harness.Observe(ServerHealth.Critical);
        harness.Observe(ServerHealth.Critical);
        await harness.WaitForNotificationsAsync(1);

        Assert.Equal(ServerAlertCategory.Critical, Assert.Single(harness.Notifications.Items).Category);
        Assert.Equal(ServerHealth.Critical, Assert.Single(harness.AlertState.Problems).Health);
    }

    /// <summary>SVA-16 rule 3 across a restart: Healthy after the restart closes the old problem, so the next outage
    /// alerts.</summary>
    [Fact]
    public async Task Restart_HealthyClosesTheRecordedProblem_TheNextOutageAlerts()
    {
        var first = await Harness.CreateAsync();
        first.Observe(ServerHealth.Offline);
        first.Observe(ServerHealth.Offline);
        await first.WaitForNotificationsAsync(1);

        await using var harness = await first.RestartAsync();
        harness.Observe(ServerHealth.Healthy);
        await harness.SettleAsync();
        Assert.Empty(harness.Notifications.Items);  // Unknown -> Healthy is silent
        Assert.Empty(harness.AlertState.Problems);

        harness.Observe(ServerHealth.Offline);       // known Healthy -> Offline, as before SVA-16
        await harness.WaitForNotificationsAsync(1);

        Assert.Equal(ServerAlertCategory.Offline, Assert.Single(harness.Notifications.Items).Category);
    }

    /// <summary>
    /// Pedro's change 2 (S6 in SVA-13): an Offline queued for the server, the server removed and re-added with the same
    /// Id while it was resolved, then the re-added server down. Exactly one toast - never two, never zero.
    /// </summary>
    [Theory]
    [InlineData(ServerHealth.Offline, ServerAlertCategory.Offline)]
    [InlineData(ServerHealth.Critical, ServerAlertCategory.Critical)]
    public async Task StaleProblem_ReaddedServerStillDown_ExactlyOneToast(ServerHealth problem, ServerAlertCategory category)
    {
        await using var harness = await Harness.CreateAsync(ServerHealth.Healthy);
        var resolving = HoldServerResolution(harness);

        harness.Observe(problem);
        await resolving.Entered.Task.WaitAsync(DeadlockGuard);
        harness.States.Remove(harness.Server.Id);
        harness.States.Set(ServerMonitoringState.Initial(harness.Server.Id));  // re-added: starts from Unknown
        resolving.Release.TrySetResult();
        await harness.SettleAsync();
        harness.Servers.GetAllOverride = null;
        Assert.Empty(harness.Notifications.Items);

        for (var cycle = 0; cycle < 4; cycle++)
        {
            harness.Observe(problem);
        }

        await harness.WaitForNotificationsAsync(1);
        Assert.Equal(category, Assert.Single(harness.Notifications.Items).Category);
        Assert.Equal(problem, Assert.Single(harness.AlertState.Problems).Health);
    }

    /// <summary>SVA-16: an intent with Previous = Unknown needs the current epoch too (it is stale like any other).</summary>
    [Fact]
    public async Task StaleFirstReadingAlert_ServerRemovedAndReadded_IsDropped()
    {
        await using var harness = await Harness.CreateAsync();
        var resolving = HoldServerResolution(harness);

        harness.Observe(ServerHealth.Critical);  // Unknown -> Critical, queued for the original server
        await resolving.Entered.Task.WaitAsync(DeadlockGuard);
        harness.States.Remove(harness.Server.Id);
        harness.States.Set(ServerMonitoringState.Initial(harness.Server.Id) with { Health = ServerHealth.Healthy });
        resolving.Release.TrySetResult();
        await harness.SettleAsync();

        Assert.Empty(harness.Notifications.Items);
        Assert.Empty(harness.AlertState.Problems);
    }

    /// <summary>SVA-16 rule 5: a delivery that reached nothing records nothing, so the next start alerts.</summary>
    [Fact]
    public async Task FailedDelivery_RecordsNothing()
    {
        var first = await Harness.CreateAsync();
        first.Notifications.Delivers = false;
        first.Observe(ServerHealth.Offline);
        first.Observe(ServerHealth.Offline);
        await first.WaitForNotificationsAsync(1);  // attempted, not delivered
        Assert.Empty(first.AlertState.Problems);

        first.Notifications.Delivers = true;
        await using var harness = await first.RestartAsync();
        harness.Observe(ServerHealth.Offline);
        harness.Observe(ServerHealth.Offline);
        await harness.WaitForNotificationsAsync(1);

        Assert.Equal(ServerAlertCategory.Offline, Assert.Single(harness.Notifications.Items).Category);
    }

    /// <summary>SVA-16 rule 5: notifications off = nothing shown or recorded; turning them on sends no old alert.</summary>
    [Fact]
    public async Task NotificationsOff_RecordNothing_AndEnablingSendsNoOldAlert()
    {
        await using var harness = await Harness.CreateAsync();
        harness.Settings.SetNotificationsEnabled(false);

        harness.Observe(ServerHealth.Offline);
        harness.Observe(ServerHealth.Offline);
        harness.Settings.SetNotificationsEnabled(true);
        harness.Observe(ServerHealth.Offline);
        await harness.SettleAsync();

        Assert.Empty(harness.Notifications.Items);
        Assert.Empty(harness.AlertState.Problems);
        Assert.Equal(0, harness.AlertState.Writes);
    }

    /// <summary>SVA-16: a problem that closed while its notification was being shown is not recorded, so it can't
    /// silence the next real outage after a restart.</summary>
    [Fact]
    public async Task ProblemClosedDuringDelivery_IsNotRecorded()
    {
        var first = await Harness.CreateAsync();
        var gate = new GatedDelivery();
        first.Notifications.HoldNext(gate);
        first.Observe(ServerHealth.Offline);
        first.Observe(ServerHealth.Offline);
        await gate.Entered.Task.WaitAsync(DeadlockGuard);
        first.Observe(ServerHealth.Healthy);  // closes it (Recovery queued behind)
        gate.Release.TrySetResult(true);
        await first.WaitForNotificationsAsync(2);
        Assert.Empty(first.AlertState.Problems);

        await using var harness = await first.RestartAsync();
        harness.Observe(ServerHealth.Offline);
        harness.Observe(ServerHealth.Offline);
        await harness.WaitForNotificationsAsync(1);

        Assert.Equal(ServerAlertCategory.Offline, Assert.Single(harness.Notifications.Items).Category);
    }

    /// <summary>SVA-16 rule 2: an Offline toast shown while the server turned Critical records nothing (Critical was
    /// never shown), so after a restart the still-Critical server alerts once.</summary>
    [Fact]
    public async Task ProblemChangedDuringDelivery_IsNotRecorded_TheNewProblemAlertsAfterARestart()
    {
        var first = await Harness.CreateAsync();
        var gate = new GatedDelivery();
        first.Notifications.HoldNext(gate);
        first.Observe(ServerHealth.Offline);
        first.Observe(ServerHealth.Offline);
        await gate.Entered.Task.WaitAsync(DeadlockGuard);
        first.Observe(ServerHealth.Critical);  // Offline -> Critical: a different problem (Recovery queued behind)
        gate.Release.TrySetResult(true);
        await first.WaitForNotificationsAsync(2);
        Assert.Empty(first.AlertState.Problems);

        await using var harness = await first.RestartAsync();
        harness.Observe(ServerHealth.Critical);
        await harness.WaitForNotificationsAsync(1);

        Assert.Equal(ServerAlertCategory.Critical, Assert.Single(harness.Notifications.Items).Category);
        Assert.Equal(ServerHealth.Critical, Assert.Single(harness.AlertState.Problems).Health);
    }

    /// <summary>SVA-16 rule 2: the record belongs to the problem that was shown. Closed and reopened while its toast
    /// was being shown, the new outage is recorded by its own toast, and only after it is delivered.</summary>
    [Fact]
    public async Task ProblemClosedAndReopenedDuringDelivery_TheOldToastRecordsNothing()
    {
        await using var harness = await Harness.CreateAsync();
        var gate = new GatedDelivery();
        harness.Notifications.HoldNext(gate);
        harness.Observe(ServerHealth.Offline);
        harness.Observe(ServerHealth.Offline);
        await gate.Entered.Task.WaitAsync(DeadlockGuard);
        harness.Notifications.Delivers = false;  // the Recovery and the new outage's own Offline toast both fail
        harness.Observe(ServerHealth.Healthy);
        harness.Observe(ServerHealth.Offline);   // a new outage, stamped anew
        gate.Release.TrySetResult(true);         // the first Offline is delivered
        await harness.WaitForNotificationsAsync(3);

        Assert.Equal(
            [ServerAlertCategory.Offline, ServerAlertCategory.Recovery, ServerAlertCategory.Offline],
            harness.Notifications.Items.Select(item => item.Category));
        Assert.Empty(harness.AlertState.Problems);  // the shown toast no longer matches the open problem; the new one was never shown
    }

    /// <summary>SVA-16 rule 6: deleting a server deletes its record and leaves nothing tracked.</summary>
    [Fact]
    public async Task RemovedServer_DeletesItsRecord()
    {
        await using var harness = await Harness.CreateAsync();
        harness.Observe(ServerHealth.Offline);
        harness.Observe(ServerHealth.Offline);
        await harness.WaitForNotificationsAsync(1);
        Assert.Single(harness.AlertState.Problems);

        harness.States.Remove(harness.Server.Id);
        await harness.SettleAsync();

        Assert.Empty(harness.AlertState.Problems);
        Assert.Equal((0, 0), harness.Coordinator.GetProblemCounts());
        Assert.Equal((0, 0, 0), harness.Coordinator.GetTrackedStateCounts());
    }

    /// <summary>SVA-16 rule 6: a record for a server that no longer exists is dropped when the app starts.</summary>
    [Fact]
    public async Task Start_DropsRecordsOfServersThatNoLongerExist()
    {
        var server = TestData.LinuxServer();
        var gone = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 8, 25, 11, 0, 0, TimeSpan.Zero);
        var store = new FakeAlertStateStore(
            new NotifiedProblem(server.Id, ServerHealth.Offline, at),
            new NotifiedProblem(gone, ServerHealth.Critical, at));

        await using var harness = await Harness.CreateAsync(server: server, alertState: store);
        await harness.SettleAsync();

        Assert.Equal([server.Id], store.Problems.Select(problem => problem.ServerId));
        Assert.Equal((1, 1), harness.Coordinator.GetProblemCounts());
    }

    /// <summary>SVA-16: when the server list could not be read, no record is dropped on a guess.</summary>
    [Fact]
    public async Task Start_ServerListUnavailable_KeepsEveryRecord()
    {
        var gone = new NotifiedProblem(Guid.NewGuid(), ServerHealth.Offline, new DateTimeOffset(2026, 8, 25, 11, 0, 0, TimeSpan.Zero));
        var store = new FakeAlertStateStore(gone);

        await using var harness = await Harness.CreateAsync(
            alertState: store,
            beforeStart: h => h.Servers.LoadStatus = ServerLoadStatus.Unavailable);
        await harness.SettleAsync();

        Assert.Equal([gone], store.Problems);
        Assert.Equal(0, store.Writes);
    }

    /// <summary>
    /// SVA-16, the network is out at start: every server fails its first cycle and nothing alerts. Known limit: if the
    /// outage lasts past a second cycle, each server alerts once.
    /// </summary>
    [Fact]
    public async Task ManyServers_OneFailedFirstCycle_ThenHealthy_NoToasts()
    {
        await using var harness = await Harness.CreateAsync();
        var servers = Enumerable.Range(0, 10).Select(_ => harness.AddServer(initial: null)).Append(harness.Server).ToList();

        foreach (var server in servers)
        {
            harness.Observe(server.Id, ServerHealth.Offline);
        }

        foreach (var server in servers)
        {
            harness.Observe(server.Id, ServerHealth.Healthy);
        }

        await harness.SettleAsync();
        Assert.Empty(harness.Notifications.Items);
        Assert.Empty(harness.AlertState.Problems);
    }

    /// <summary>SVA-16: a record that could not be saved still stops repeats in this session (in memory).</summary>
    [Fact]
    public async Task FailedSave_StillStopsRepeatsInTheSession()
    {
        await using var harness = await Harness.CreateAsync();
        harness.AlertState.FailWrites = true;
        harness.Observe(ServerHealth.Critical);
        await harness.WaitForNotificationsAsync(1);

        harness.Observe(ServerHealth.Unknown);
        harness.Observe(ServerHealth.Critical);
        await harness.SettleAsync();

        Assert.Single(harness.Notifications.Items);
        Assert.Equal((1, 1), harness.Coordinator.GetProblemCounts());
    }

    /// <summary>
    /// #157 follow-up: StopAsync itself saves a record the worker could not. The worker's save of the closed problem
    /// fails; the save at stop writes it, so the next start does not see a problem that already ended.
    /// </summary>
    [Fact]
    public async Task StopAsync_SavesTheRecordTheWorkerCouldNot()
    {
        await using var harness = await Harness.CreateAsync();
        harness.Observe(ServerHealth.Critical);
        await harness.WaitForNotificationsAsync(1);
        Assert.Equal(ServerHealth.Critical, Assert.Single(harness.AlertState.Problems).Health);

        harness.AlertState.FailWrites = true;
        harness.Observe(ServerHealth.Healthy);   // closes it; the worker's save fails
        await harness.SettleAsync();
        Assert.Single(harness.AlertState.Problems);
        var writesBeforeStop = harness.AlertState.Writes;

        harness.AlertState.FailWrites = false;
        await harness.Coordinator.StopAsync(CancellationToken.None).WaitAsync(DeadlockGuard);

        Assert.Equal(writesBeforeStop + 1, harness.AlertState.Writes);
        Assert.Empty(harness.AlertState.Problems);
    }

    /// <summary>
    /// #157 follow-up: after a timed-out stop, StopAsync and the worker can both want to save. The worker is still
    /// writing an older snapshot (the open Critical) when the problem closes and StopAsync saves; the file must end with
    /// the newer snapshot (nothing open), never with the older one landing last.
    /// </summary>
    [Fact]
    public async Task ConcurrentSavesAfterATimedOutStop_NeverLetAnOlderSnapshotWin()
    {
        await using var harness = await Harness.CreateAsync();
        var hold = harness.AlertState.HoldNextWrite();
        harness.Observe(ServerHealth.Critical);
        await hold.Entered.Task.WaitAsync(DeadlockGuard);     // the worker is writing [Critical]

        harness.Observe(ServerHealth.Healthy);                 // the newest snapshot is now empty
        using var timedOut = new CancellationTokenSource();
        timedOut.Cancel();                                     // the host's shutdown bound has already elapsed
        await harness.Coordinator.StopAsync(timedOut.Token).WaitAsync(DeadlockGuard);  // never waits for the file

        hold.Release.TrySetResult();
        await hold.Returned.Task.WaitAsync(DeadlockGuard);
        await harness.AlertState.WaitForStoredAsync(2).WaitAsync(DeadlockGuard);

        Assert.Empty(harness.AlertState.Problems);
    }

    /// <summary>SVA-16 restart through the real file: a second coordinator over the same alert-state.json.</summary>
    [Fact]
    public async Task Restart_ThroughTheRealFile_DoesNotRepeatTheSameProblem()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sm-alert-restart-" + Guid.NewGuid().ToString("N"));
        var options = new AlertStateStorageOptions { FilePath = Path.Combine(directory, "alert-state.json") };
        var server = TestData.LinuxServer();
        try
        {
            var firstToasts = await RunProcessAsync();
            Assert.Equal(1, firstToasts);
            Assert.True(File.Exists(options.FilePath));

            Assert.Equal(0, await RunProcessAsync());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        async Task<int> RunProcessAsync()
        {
            var states = new ServerMonitoringStateStore();
            var servers = new FakeServerService();
            servers.Servers.Add(server);
            var notifications = new RecordingNotificationService();
            await using var coordinator = new ServerAlertCoordinator(
                states,
                servers,
                new FakeNotificationSettingsService(),
                notifications,
                new FakeLocalizationService(),
                new JsonAlertStateStore(options, NullLogger<JsonAlertStateStore>.Instance),
                NullLogger<ServerAlertCoordinator>.Instance);
            await coordinator.StartAsync(CancellationToken.None);
            states.Set(ServerMonitoringState.Initial(server.Id));
            states.Set(states.Get(server.Id) with { Health = ServerHealth.Offline, ConsecutiveFailures = 1 });
            states.Set(states.Get(server.Id) with { Health = ServerHealth.Offline, ConsecutiveFailures = 2 });
            await coordinator.FlushAsync().WaitAsync(DeadlockGuard);
            await coordinator.StopAsync(CancellationToken.None);
            return notifications.Items.Count;
        }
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
            new FakeAlertStateStore(),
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
        private Harness(Server server, FakeAlertStateStore? alertState = null)
        {
            Server = server;
            Servers.Servers.Add(server);
            AlertState = alertState ?? new FakeAlertStateStore();
            Coordinator = new ServerAlertCoordinator(
                States,
                Servers,
                Settings,
                Notifications,
                new FakeLocalizationService(),
                AlertState,
                NullLogger<ServerAlertCoordinator>.Instance,
                Time);
        }

        /// <summary>SVA-16: what alert-state.json would hold; pass it to <see cref="RestartAsync"/> for a new process.</summary>
        public FakeAlertStateStore AlertState { get; }

        public Server Server { get; }
        public ServerMonitoringStateStore States { get; } = new();
        public FakeServerService Servers { get; } = new();
        public FakeNotificationSettingsService Settings { get; } = new();
        public RecordingNotificationService Notifications { get; } = new();
        public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 8, 25, 12, 0, 0, TimeSpan.Zero));
        public ServerAlertCoordinator Coordinator { get; }

        public static async Task<Harness> CreateAsync(
            ServerHealth? initial = null,
            Server? server = null,
            FakeAlertStateStore? alertState = null,
            Action<Harness>? beforeStart = null)
        {
            var harness = new Harness(server ?? TestData.LinuxServer(), alertState);
            beforeStart?.Invoke(harness);
            if (initial is not null)
            {
                harness.States.Set(ServerMonitoringState.Initial(harness.Server.Id) with { Health = initial.Value });
            }

            await harness.Coordinator.StartAsync(CancellationToken.None);
            return harness;
        }

        public void SetHealth(ServerHealth health, bool isRefreshing = false) =>
            States.Set(States.Get(Server.Id) with { Health = health, IsRefreshing = isRefreshing });

        /// <summary>
        /// SVA-16: one monitoring reading as the engine writes it - a failed cycle (Offline or Unknown) adds one to
        /// ConsecutiveFailures, a successful one (Healthy, Warning, Critical) resets it.
        /// </summary>
        public void Observe(ServerHealth health) => Observe(Server.Id, health);

        public void Observe(Guid serverId, ServerHealth health)
        {
            var current = States.Get(serverId);
            var failed = health is ServerHealth.Offline or ServerHealth.Unknown;
            States.Set(current with
            {
                Health = health,
                ConsecutiveFailures = failed ? current.ConsecutiveFailures + 1 : 0
            });
        }

        /// <summary>SVA-16: the app starts again - a new state store and coordinator over the same alert-state.json.</summary>
        public async Task<Harness> RestartAsync()
        {
            await DisposeAsync();
            var next = new Harness(Server, AlertState);
            next.Notifications.Delivers = Notifications.Delivers;
            await next.Coordinator.StartAsync(CancellationToken.None);
            return next;
        }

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
