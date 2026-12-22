using ServerMonitor.Core.Enums;

namespace ServerMonitor.App.Services;

/// <summary>
/// SVA-16: the last problem (Offline or Critical) the app actually showed a notification for, per server Id. It is
/// what stops the same ongoing problem from alerting again after a restart; it never holds an address, a name or a
/// metric.
/// </summary>
public sealed record NotifiedProblem(Guid ServerId, ServerHealth Health, DateTimeOffset NotifiedAtUtc);
