namespace ServerMonitor.Core.Models;

/// <summary>
/// How the disk list (SVA-71) ended in one collection. Only <see cref="Complete"/> proves that a disk missing from the
/// list is gone: every other value keeps the disks read earlier (see <c>EffectiveDiskTracker</c>).
/// </summary>
public enum DiskListStatus
{
    /// <summary>The collection has no disk list (an older source, or a snapshot built elsewhere).</summary>
    NotRead = 0,

    /// <summary>df exited 0, every row it printed was read and nothing was cut: a missing disk is removed.</summary>
    Complete,

    /// <summary>df exited 1 (one disk could not be read), a row did not parse, or the list was cut to its limit.</summary>
    Partial,

    /// <summary>The list hit its own limit, or <c>timeout</c> ended df (exit 124). Starts the pause.</summary>
    TimedOut,

    /// <summary>The list ran and failed otherwise: another exit status, bad output, or an SSH error on its channel.</summary>
    Failed,

    /// <summary>Too little of the operation's budget was left to run the list.</summary>
    Skipped,

    /// <summary>Not run: the list timed out on this server a short while ago.</summary>
    Paused
}
