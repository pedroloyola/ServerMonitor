using ServerMonitor.Core.Enums;

namespace ServerMonitor.Core.Models;

public sealed record ServerMetricsCollectionResult
{
    public ServerMetricsSnapshot? Snapshot { get; init; }

    public MetricsCollectionErrorCode ErrorCode { get; init; }

    public SshConnectionResult? ConnectionResult { get; init; }

    /// <summary>
    /// SVA-71 PR 2: disks this collection removed from the server's disk state (missing from a complete list, or held
    /// for an hour), with their last values. Set by the metrics store; empty otherwise. Read only to keep a removal
    /// from sounding like a recovery.
    /// </summary>
    public IReadOnlyList<ServerDiskUsage> RemovedDisks { get; init; } = [];

    public bool IsSuccess => Snapshot is not null && ErrorCode == MetricsCollectionErrorCode.None;

    public static ServerMetricsCollectionResult Success(
        ServerMetricsSnapshot snapshot,
        SshConnectionResult connectionResult) => new()
    {
        Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot)),
        ConnectionResult = connectionResult ?? throw new ArgumentNullException(nameof(connectionResult))
    };

    public static ServerMetricsCollectionResult Failure(
        MetricsCollectionErrorCode errorCode,
        SshConnectionResult? connectionResult = null) => new()
    {
        ErrorCode = errorCode == MetricsCollectionErrorCode.None
            ? throw new ArgumentOutOfRangeException(nameof(errorCode))
            : errorCode,
        ConnectionResult = connectionResult
    };
}
