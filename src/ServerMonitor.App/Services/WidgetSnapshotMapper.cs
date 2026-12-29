using ServerMonitor.App.ViewModels;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Monitoring;
using ServerMonitor.WidgetContract;

namespace ServerMonitor.App.Services;

/// <summary>
/// Pure Core→wire mapping for the widget snapshot. No I/O, fully testable. It reuses the product's
/// per-server health exactly as the engine computed it (§20 — never recomputes thresholds, so the
/// widget can't disagree with the dashboard), derives the fleet overall via the shared precedence
/// (§21), and enforces data minimization by construction: only an opaque id, a sanitized name, health,
/// normalized percentages, and a freshness timestamp cross the boundary (§9). Hidden servers are
/// excluded — only the visible/active fleet appears (§34) — and the result is capped at
/// <see cref="WidgetSchema.MaxServers"/> (§18).
/// <para>
/// UI.9 B1 adds two optional fields, both derived from rules the app ALREADY owns, never a second copy:
/// <c>attentionMetric</c> is the metric of D-UI4-PRIORITY's <see cref="PriorityProblemSelector"/> run over
/// this one server with the engine's own thresholds (D-UI9-2), and <c>staleAfterSeconds</c> is
/// <see cref="StalePolicy"/> over the server's normalized <see cref="RefreshIntervalPolicy"/> interval
/// (D-UI9-3). Only the metric is copied from the selector's result — never its name or severity (V-RC-6).
/// </para>
/// </summary>
public static class WidgetSnapshotMapper
{
    /// <summary>
    /// Builds a snapshot from the current fleet. <paramref name="stateOf"/> and
    /// <paramref name="metricsOf"/> read the live per-server monitoring state and last metrics — the
    /// same sources the dashboard binds to — so the snapshot reflects exactly what the app shows.
    /// <paramref name="thresholds"/> must be the engine's own instance (<c>MonitoringOptions.Thresholds</c>), and
    /// <paramref name="diskSource"/> its <c>MonitoringOptions.DiskHealth</c>: the disk percent, its used and total GB and
    /// the attention metric all come from <see cref="DiskReadings.Effective"/>, the disk the card shows (SVA-71).
    /// </summary>
    public static WidgetStateSnapshot Map(
        IReadOnlyList<Server> servers,
        Func<Guid, ServerMonitoringState> stateOf,
        Func<Guid, ServerMetricsSnapshot?> metricsOf,
        MonitoringThresholds thresholds,
        DateTimeOffset generatedAtUtc,
        DiskHealthSource diskSource = DiskHealthSource.SystemDisk)
    {
        ArgumentNullException.ThrowIfNull(servers);
        ArgumentNullException.ThrowIfNull(stateOf);
        ArgumentNullException.ThrowIfNull(metricsOf);
        ArgumentNullException.ThrowIfNull(thresholds);

        var priority = new PriorityProblemSelector(thresholds, diskSource);

        var included = new List<WidgetServerState>(Math.Min(servers.Count, WidgetSchema.MaxServers));
        foreach (var server in servers)
        {
            if (server.IsHidden)
            {
                // §34: only servers that are part of the active/visible fleet enter the widget.
                continue;
            }

            if (included.Count >= WidgetSchema.MaxServers)
            {
                // §18: hard bound; the (rare) overflow is dropped deterministically in fleet order.
                break;
            }

            var state = stateOf(server.Id);
            var metrics = metricsOf(server.Id);
            var disk = DiskReadings.Effective(metrics, diskSource);
            var health = MapHealth(state.Health);

            included.Add(new WidgetServerState
            {
                Id = server.Id,
                DisplayName = WidgetDisplayName.Sanitize(server.Name),
                Health = health,
                CpuUsagePercent = Normalize(metrics?.CpuUsagePercent),
                MemoryUsagePercent = Normalize(metrics?.MemoryUsagePercent),
                DiskUsagePercent = Normalize(disk?.UsagePercent),
                MemoryUsedGb = Gib(metrics?.MemoryUsedBytes),
                MemoryTotalGb = Gib(metrics?.MemoryTotalBytes),
                DiskUsedGb = Gib(disk?.UsedBytes),
                DiskTotalGb = Gib(disk?.TotalBytes),
                UptimeSeconds = metrics?.Uptime is { } up && up > TimeSpan.Zero ? (long)up.TotalSeconds : null,
                LastUpdatedUtc = state.LastSuccessAt,
                AttentionMetric = AttentionMetric(priority, server.Id, state.Health, metrics),
                StaleAfterSeconds = StaleAfterSeconds(server.RefreshIntervalSeconds)
            });
        }

        var overall = WidgetHealthPrecedence.Worst(SelectHealth(included));

        return new WidgetStateSnapshot
        {
            SchemaVersion = WidgetSchema.CurrentVersion,
            GeneratedAtUtc = generatedAtUtc,
            OverallHealth = overall,
            Servers = included
        };
    }

    /// <summary>
    /// SVA-4: corrects a snapshot left by an earlier session against the fleet that was saved since. The list
    /// is saved before the widget file, so a crash or a failed widget write between the two leaves names the
    /// user renamed, hid or deleted. This keeps every reading, health and timestamp exactly as they were
    /// (Cortex L-1: never "no data", never fresher than it is), drops each entry whose server is gone or
    /// hidden (§34), and gives the rest their current sanitized name. Entries keep their order, and a
    /// server the old file never had is left for the first cycle to add. Returns <c>null</c> when nothing
    /// needs correcting, so an ordinary start writes nothing. Pure, no I/O.
    /// </summary>
    public static WidgetStateSnapshot? ReconcileFleet(WidgetStateSnapshot lastWritten, IReadOnlyList<Server> servers)
    {
        ArgumentNullException.ThrowIfNull(lastWritten);
        ArgumentNullException.ThrowIfNull(servers);

        var visible = new Dictionary<Guid, string>(servers.Count);
        foreach (var server in servers)
        {
            if (!server.IsHidden)
            {
                visible.TryAdd(server.Id, WidgetDisplayName.Sanitize(server.Name));
            }
        }

        var kept = new List<WidgetServerState>(lastWritten.Servers.Count);
        var changed = false;
        foreach (var entry in lastWritten.Servers)
        {
            if (!visible.TryGetValue(entry.Id, out var name))
            {
                changed = true; // deleted or hidden since it was written
                continue;
            }

            if (!string.Equals(entry.DisplayName, name, StringComparison.Ordinal))
            {
                changed = true;
                kept.Add(entry with { DisplayName = name });
                continue;
            }

            kept.Add(entry);
        }

        if (!changed)
        {
            return null;
        }

        return lastWritten with
        {
            OverallHealth = WidgetHealthPrecedence.Worst(SelectHealth(kept)),
            Servers = kept
        };
    }

    /// <summary>Maps domain health to wire health 1:1 — the single source of truth stays the engine.</summary>
    public static WidgetHealth MapHealth(ServerHealth health) => health switch
    {
        ServerHealth.Healthy => WidgetHealth.Healthy,
        ServerHealth.Warning => WidgetHealth.Warning,
        ServerHealth.Critical => WidgetHealth.Critical,
        ServerHealth.Offline => WidgetHealth.Offline,
        _ => WidgetHealth.Unknown
    };

    /// <summary>
    /// The per-server stale threshold the app itself applies: <see cref="StalePolicy.StaleAfter"/> over the
    /// normalized refresh interval. Always inside the contract bounds (proved by test, V-RC-4).
    /// </summary>
    public static int StaleAfterSeconds(int refreshIntervalSeconds) =>
        (int)StalePolicy.StaleAfter(RefreshIntervalPolicy.ToInterval(refreshIntervalSeconds)).TotalSeconds;

    // D-UI9-2: the priority rule over this single server. The selector already yields nothing unless the
    // ENGINE says Warning/Critical and a snapshot exists (Offline/Unknown never produce a reason). The name
    // is deliberately not passed and only the metric is read back (V-RC-6c).
    private static string? AttentionMetric(
        PriorityProblemSelector priority, Guid serverId, ServerHealth health, ServerMetricsSnapshot? metrics)
    {
        var problem = priority.Select([new PriorityServerInput(serverId, string.Empty, health, metrics)]);
        return problem?.Metric switch
        {
            PriorityMetric.Cpu => WidgetAttentionMetrics.Cpu,
            PriorityMetric.Memory => WidgetAttentionMetrics.Memory,
            PriorityMetric.Disk => WidgetAttentionMetrics.Disk,
            _ => null
        };
    }

    // null stays null (unknown ≠ zero, §19); a present value is clamped into [0, 100], and a non-finite
    // value degrades to unknown rather than emitting NaN/Infinity onto the wire.
    private static double? Normalize(double? value)
    {
        if (value is not { } percent || double.IsNaN(percent) || double.IsInfinity(percent))
        {
            return null;
        }

        return Math.Clamp(percent, 0d, 100d);
    }

    // Bytes → GiB; null/negative stays null (unknown ≠ zero). A benign resource size, not sensitive.
    private static double? Gib(long? bytes) =>
        bytes is { } b && b >= 0 ? b / 1073741824d : null;

    private static IEnumerable<WidgetHealth> SelectHealth(List<WidgetServerState> servers)
    {
        foreach (var server in servers)
        {
            yield return server.Health;
        }
    }
}
