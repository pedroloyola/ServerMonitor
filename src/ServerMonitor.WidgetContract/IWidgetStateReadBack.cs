namespace ServerMonitor.WidgetContract;

/// <summary>
/// Reads back the snapshot a <see cref="IWidgetStateWriter"/> last committed, so the app can correct, at
/// startup, a snapshot that still names a server the user renamed, hid or deleted before a crash or a
/// failed write (SVA-4). Local file only: the same path the writer replaces, never the network.
/// <para>
/// Best-effort and untrusted: implementations return <c>null</c> for a missing, oversized or malformed
/// file and never throw, except to honour cancellation. The caller still validates the result.
/// </para>
/// </summary>
public interface IWidgetStateReadBack
{
    Task<WidgetStateSnapshot?> TryReadLastWrittenAsync(CancellationToken cancellationToken = default);
}
