using ServerMonitor.App.Services;

namespace ServerMonitor.App.Tests.Fakes;

/// <summary>
/// SVA-16: an in-memory <see cref="IAlertStateStore"/>. It keeps what was last written, so a second coordinator over
/// the same instance is a restart. <see cref="FailWrites"/> reports failure like a locked or full disk would.
/// <see cref="HoldNextWrite"/> parks the next write (a slow disk) outside the fake's own lock, so another write can
/// run meanwhile.
/// </summary>
internal sealed class FakeAlertStateStore : IAlertStateStore
{
    private readonly object _sync = new();
    private readonly List<(int Count, TaskCompletionSource Signal)> _storedWaiters = [];
    private NotifiedProblem[] _problems = [];
    private WriteHold? _hold;
    private int _stored;

    public FakeAlertStateStore(params NotifiedProblem[] problems) => _problems = problems;

    public int Writes { get; private set; }

    public bool FailWrites { get; set; }

    public IReadOnlyList<NotifiedProblem> Problems
    {
        get
        {
            lock (_sync)
            {
                return _problems;
            }
        }
    }

    public IReadOnlyList<NotifiedProblem> Read()
    {
        lock (_sync)
        {
            return _problems;
        }
    }

    public bool TryWrite(IReadOnlyCollection<NotifiedProblem> problems)
    {
        NotifiedProblem[] copy = [.. problems];  // the snapshot as it was handed over
        WriteHold? hold;
        lock (_sync)
        {
            Writes++;
            hold = _hold;
            _hold = null;
        }

        try
        {
            if (hold is not null)
            {
                hold.Entered.TrySetResult();
                hold.Release.Task.Wait();  // deliberately synchronous, like a file write
            }

            lock (_sync)
            {
                if (FailWrites)
                {
                    return false;
                }

                _problems = copy;
                _stored++;
                foreach (var waiter in _storedWaiters.Where(waiter => _stored >= waiter.Count).ToArray())
                {
                    waiter.Signal.TrySetResult();
                    _storedWaiters.Remove(waiter);
                }

                return true;
            }
        }
        finally
        {
            hold?.Returned.TrySetResult();
        }
    }

    /// <summary>Parks the next write until <see cref="WriteHold.Release"/> completes.</summary>
    public WriteHold HoldNextWrite()
    {
        var hold = new WriteHold();
        lock (_sync)
        {
            _hold = hold;
        }

        return hold;
    }

    /// <summary>Completes once <paramref name="count"/> writes have been stored (failed ones do not count).</summary>
    public Task WaitForStoredAsync(int count)
    {
        lock (_sync)
        {
            if (_stored >= count)
            {
                return Task.CompletedTask;
            }

            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _storedWaiters.Add((count, signal));
            return signal.Task;
        }
    }

    internal sealed class WriteHold
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Returned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
