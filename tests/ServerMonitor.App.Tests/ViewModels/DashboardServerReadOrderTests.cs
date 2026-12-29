using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;

namespace ServerMonitor.App.Tests.ViewModels;

/// <summary>
/// SVA-81: the overview reads the server list on load and on every change, and those reads can end out of order. A
/// read is applied only when no newer one was: an older list that ends late never replaces a newer one, and a failed
/// read leaves the list that is shown. Synthetic .local servers only.
/// </summary>
public sealed class DashboardServerReadOrderTests
{
    [Fact]
    public async Task An_older_list_that_ends_late_does_not_replace_a_newer_one()
    {
        var (kit, alpha, beta) = TwoServers();
        var older = new TaskCompletionSource<IReadOnlyList<Server>>();
        Script(kit, older.Task, Task.FromResult<IReadOnlyList<Server>>([alpha, beta]));

        var first = kit.Dashboard.LoadAsync();
        await kit.Dashboard.LoadAsync();
        Assert.Equal(["alpha", "beta"], Names(kit));

        older.SetResult([alpha]);
        await first;

        Assert.Equal(["alpha", "beta"], Names(kit));
        Assert.Equal(2, kit.Dashboard.HealthSummary.Total);
        Assert.False(kit.Dashboard.IsLoading);
        Assert.False(kit.Dashboard.IsOperationErrorOpen);
    }

    [Fact]
    public async Task An_older_read_that_fails_after_a_newer_one_was_shown_raises_no_error()
    {
        var (kit, alpha, beta) = TwoServers();
        var older = new TaskCompletionSource<IReadOnlyList<Server>>();
        Script(kit, older.Task, Task.FromResult<IReadOnlyList<Server>>([alpha, beta]));

        var first = kit.Dashboard.LoadAsync();
        await kit.Dashboard.LoadAsync();
        older.SetException(new IOException("synthetic"));
        await first;

        Assert.Equal(["alpha", "beta"], Names(kit));
        Assert.False(kit.Dashboard.IsOperationErrorOpen);
    }

    [Fact]
    public async Task A_newer_read_that_fails_keeps_the_list_shown_and_reports_it()
    {
        var (kit, alpha, beta) = TwoServers();
        Script(
            kit,
            Task.FromResult<IReadOnlyList<Server>>([alpha, beta]),
            Task.FromException<IReadOnlyList<Server>>(new IOException("synthetic")));

        await kit.Dashboard.LoadAsync();
        await kit.Dashboard.LoadAsync();

        Assert.Equal(["alpha", "beta"], Names(kit));
        Assert.True(kit.Dashboard.IsOperationErrorOpen);
    }

    [Fact]
    public async Task A_late_list_still_applies_when_every_newer_read_failed()
    {
        // Nothing newer was shown, so the late list is the newest valid one.
        var (kit, alpha, beta) = TwoServers();
        var later = new TaskCompletionSource<IReadOnlyList<Server>>();
        Script(
            kit,
            Task.FromResult<IReadOnlyList<Server>>([alpha]),
            later.Task,
            Task.FromException<IReadOnlyList<Server>>(new IOException("synthetic")));

        await kit.Dashboard.LoadAsync();
        var pending = kit.Dashboard.LoadAsync();
        await kit.Dashboard.LoadAsync();
        Assert.Equal(["alpha"], Names(kit));

        later.SetResult([alpha, beta]);
        await pending;

        Assert.Equal(["alpha", "beta"], Names(kit));
    }

    private static (Ui4TestKit.Harness Kit, Server Alpha, Server Beta) TwoServers()
    {
        var fleet = new Ui4TestKit.Fleet()
            .Add("alpha", ServerHealth.Healthy, cpu: 10)
            .Add("beta", ServerHealth.Healthy, cpu: 20);
        var kit = Ui4TestKit.Create(fleet);
        return (kit, fleet.Entries[0].Server, fleet.Entries[1].Server);
    }

    private static void Script(Ui4TestKit.Harness kit, params Task<IReadOnlyList<Server>>[] reads)
    {
        var queue = new Queue<Task<IReadOnlyList<Server>>>(reads);
        kit.Servers.GetAllOverride = _ => queue.Dequeue();
    }

    private static string[] Names(Ui4TestKit.Harness kit) => [.. kit.Dashboard.VisibleServers.Select(card => card.Name)];
}
