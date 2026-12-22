using ServerMonitor.App.Services;

namespace ServerMonitor.App.Tests.Fakes;

/// <summary>
/// SVA-66: an in-memory <see cref="IOnboardingDismissalStore"/> that counts every read and write.
/// <see cref="FailWrites"/> reports failure like a locked or full disk would; <see cref="ThrowOnRead"/> and
/// <see cref="ThrowOnWrite"/> break the store's own contract, so the caller's last line of defence is testable.
/// <see cref="ReadGate"/>, when set, holds the read until the test completes it (a slow disk).
/// </summary>
internal sealed class FakeOnboardingDismissalStore(bool dismissed = false) : IOnboardingDismissalStore
{
    public bool Dismissed { get; private set; } = dismissed;

    public int Reads { get; private set; }

    public int Writes { get; private set; }

    public bool FailWrites { get; set; }

    public Exception? ThrowOnRead { get; set; }

    public Exception? ThrowOnWrite { get; set; }

    public TaskCompletionSource? ReadGate { get; set; }

    public bool ReadDismissed()
    {
        Reads++;
        ReadGate?.Task.Wait(TimeSpan.FromMinutes(5));
        if (ThrowOnRead is not null)
        {
            throw ThrowOnRead;
        }

        return Dismissed;
    }

    public bool TryWriteDismissed()
    {
        Writes++;
        if (ThrowOnWrite is not null)
        {
            throw ThrowOnWrite;
        }

        if (FailWrites)
        {
            return false;
        }

        Dismissed = true;
        return true;
    }
}
