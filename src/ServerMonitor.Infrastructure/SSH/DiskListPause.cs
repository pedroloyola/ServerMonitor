using System.Collections.Concurrent;
using ServerMonitor.Core.Models;

namespace ServerMonitor.Infrastructure.SSH;

/// <summary>
/// SVA-71 PR 2: after the disk list times out on a server (our own limit, or <c>timeout</c> ending df with exit 124),
/// the list is not run there for <see cref="Duration"/>. Closing the channel does not always end the remote df (macOS has
/// no <c>timeout</c>, and on Linux it cannot end a process in uninterruptible sleep), so a stuck mount would otherwise
/// leave one more stuck process on the server at every reading. A list that ends (complete or partial) clears it.
/// In memory only, one per <see cref="SshConnectionService"/>: a restart clears it. Keyed by server id and its host and
/// port, so another address starts clean; an entry for a removed server simply runs out.
/// </summary>
internal sealed class DiskListPause(TimeProvider clock)
{
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<(Guid Id, string Host, int Port), DateTimeOffset> _until = new();

    public bool IsPaused(Server server)
    {
        ArgumentNullException.ThrowIfNull(server);
        var key = Key(server);
        if (!_until.TryGetValue(key, out var until))
        {
            return false;
        }

        if (clock.GetUtcNow() < until)
        {
            return true;
        }

        _until.TryRemove(new KeyValuePair<(Guid, string, int), DateTimeOffset>(key, until));
        return false;
    }

    public void Record(Server server, DiskListStatus status)
    {
        ArgumentNullException.ThrowIfNull(server);
        switch (status)
        {
            case DiskListStatus.TimedOut:
                _until[Key(server)] = clock.GetUtcNow() + Duration;
                break;
            case DiskListStatus.Complete or DiskListStatus.Partial:
                _until.TryRemove(Key(server), out _);
                break;
        }
    }

    private static (Guid, string, int) Key(Server server) =>
        (server.Id, (server.Host ?? string.Empty).Trim().ToLowerInvariant(), server.Port);
}
