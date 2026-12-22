using System.Text.RegularExpressions;

namespace ServerMonitor.App.Tests.Architecture;

/// <summary>
/// SVA-18 rules 1, 4 and 5 at the source level: the built-in history of a server is deleted from exactly one place,
/// the confirmed removal in the dashboard. Hide, edit, OS change and backup restore never reach it, and nothing
/// infers a deletion from a server missing from the list.
/// </summary>
public sealed partial class ServerHistoryRemovalBoundaryTests
{
    [Fact]
    public void Only_the_confirmed_removal_deletes_a_servers_history()
    {
        var callers = AppSourceTree.Files(".cs")
            .Where(path => ServerRemovedCall().IsMatch(AppSourceTree.CodeWithoutComments(path)))
            .ToArray();

        Assert.Equal(["ViewModels/DashboardViewModel.cs"], callers);
    }

    [Fact]
    public void The_dashboard_calls_it_only_after_a_successful_removal()
    {
        var code = AppSourceTree.CodeWithoutComments("ViewModels/DashboardViewModel.cs");
        var method = code[code.IndexOf("private async Task RemoveServerAsync(Server server)", StringComparison.Ordinal)..];
        method = method[..method.IndexOf("private void SetServers", StringComparison.Ordinal)];

        Assert.Single(ServerRemovedCall().Matches(code));
        var confirm = method.IndexOf("ConfirmRemoveAsync", StringComparison.Ordinal);
        var remove = method.IndexOf("_serverProfileService.RemoveAsync", StringComparison.Ordinal);
        var success = method.IndexOf("else", remove, StringComparison.Ordinal);
        var call = ServerRemovedCall().Match(method).Index;
        Assert.True(confirm >= 0 && remove > confirm && success > remove && call > success);
    }

    [Fact]
    public void Only_the_writer_deletes_one_servers_rows()
    {
        var callers = AppSourceTree.Files(".cs")
            .Where(path => DeleteServerCall().IsMatch(AppSourceTree.CodeWithoutComments(path)))
            .ToArray();

        Assert.Equal(["Services/HistoryWriterService.cs", "Services/ServerHistoryRemoval.cs"], callers);
    }

    [GeneratedRegex(@"\.ServerRemoved\s*\(")]
    private static partial Regex ServerRemovedCall();

    [GeneratedRegex(@"\.DeleteServerAsync\s*\(")]
    private static partial Regex DeleteServerCall();
}
