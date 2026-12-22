using ServerMonitor.App.Services;

namespace ServerMonitor.App.Tests.Fakes;

/// <summary>
/// SVA-16: an in-memory <see cref="IAlertStateStore"/>. It keeps what was last written, so a second coordinator over
/// the same instance is a restart. <see cref="FailWrites"/> reports failure like a locked or full disk would.
/// </summary>
internal sealed class FakeAlertStateStore : IAlertStateStore
{
    private readonly object _sync = new();
    private NotifiedProblem[] _problems = [];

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
        lock (_sync)
        {
            Writes++;
            if (FailWrites)
            {
                return false;
            }

            _problems = [.. problems];
            return true;
        }
    }
}
