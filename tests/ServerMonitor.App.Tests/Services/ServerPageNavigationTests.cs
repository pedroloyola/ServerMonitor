using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ServerMonitor.App.Controls.Primitives;
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Architecture;
using ServerMonitor.App.Tests.Fakes;
using ServerMonitor.App.Tests.ViewModels;
using ServerMonitor.App.ViewModels;
using ServerMonitor.App.Views;
using ServerMonitor.Core.Enums;
using ServerMonitor.Features;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// M16: a contributed server page, against the REAL <see cref="NavigationService"/> and host over a recorded frame (pages
/// are sentinels; the detail page hosts the REAL <see cref="ServerDetailViewModel"/>). With no page contributed nothing
/// changes; a page opens for a listed server only, with a fresh view per visit; its way back is that server's detail page.
/// </summary>
public sealed class ServerPageNavigationTests
{
    private sealed class View(Guid serverId)
    {
        public Guid ServerId { get; } = serverId;
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private static ServerPage Page(string id, int order = 0, Func<Guid, object>? factory = null, string? detail = null, string? icon = null) =>
        new(id, order, "TitleKey." + id, factory ?? (serverId => new View(serverId)), detail, icon);

    private static ShellContributionHost Host(ShellContributions contributions, ILogger? logger = null) =>
        new(contributions, logger ?? NullLogger.Instance, key => "Title of " + key, view => view is View);

    // ---------------------------------------------------------------- with none, nothing changes

    [Fact]
    public void WithNoServerPages_TheHostHasNoRows_AndNoIdIsAServerPage()
    {
        var host = Host(ShellContributions.Empty);

        Assert.Empty(host.ServerPageEntries);
        Assert.False(host.IsServerPage("any.page"));
        Assert.False(host.IsServerPage(null));
        Assert.False(host.TryCreateServerPage("any.page", Guid.NewGuid(), out _, out _));
    }

    [Fact]
    public async Task WithNoServerPages_GoingToOne_ChangesNothing_AndTheDetailPageStays()
    {
        var world = await World.CreateAsync(ShellContributions.Empty);
        var id = world.Fleet.IdOf("web");
        world.Navigation.GoToServerDetail(id, ServerDetailOrigin.Servers);
        var detail = world.Host.Content;
        var navigated = 0;
        world.Navigation.Navigated += (_, _) => navigated++;

        world.Navigation.GoToServerPage("never.contributed", id, "web");

        Assert.Same(detail, world.Host.Content);
        Assert.Equal(NavigationDestination.Detail, world.Navigation.CurrentDestination);
        Assert.Equal(0, navigated);
        Assert.Empty(world.PageViews);
    }

    [Fact]
    public async Task WithNoServerPages_OpenServerPage_FromTheDetailPage_DoesNothing()
    {
        var world = await World.CreateAsync(ShellContributions.Empty);
        world.Navigation.GoToServerDetail(world.Fleet.IdOf("web"), ServerDetailOrigin.Servers);
        var detail = Assert.Single(world.DetailViews);

        detail.ViewModel.OpenServerPage("never.contributed");

        Assert.Same(detail, world.Host.Content);
        Assert.False(detail.Disposed);
        Assert.Equal(ServerDetailReturnTarget.None, detail.ViewModel.TakeReturnFocus(out _)); // no row memory pending
    }

    // ---------------------------------------------------------------- the host

    [Fact]
    public void Rows_AreArrangedOnce_ByTheSameRule_WithBuiltInIdsReserved_AndNoFactoryRuns()
    {
        var logger = new RecordingLogger();
        var calls = 0;
        var host = Host(ShellContributions.Empty.WithServerPages([
            Page("b.page", 1, _ => { calls++; return new View(Guid.Empty); }),
            Page("a.page", 1, detail: "DetailKey", icon: "M0,0 L20,20"),
            Page("servers"),
            Page("explore"),
            Page("a.page", -5),
        ]), logger);

        Assert.Equal(["a.page", "b.page"], host.ServerPageEntries.Select(entry => entry.Id));
        Assert.Equal("Title of TitleKey.a.page", host.ServerPageEntries[0].Title);
        Assert.Equal("Title of DetailKey", host.ServerPageEntries[0].Detail);
        Assert.Equal("M0,0 L20,20", host.ServerPageEntries[0].IconPathData);
        Assert.Null(host.ServerPageEntries[1].Detail);
        Assert.Null(host.ServerPageEntries[1].IconPathData);
        Assert.Same(host.ServerPageEntries, host.ServerPageEntries);
        Assert.Equal(0, calls);
        Assert.Equal(3, logger.Entries.Count(entry => entry.Level == LogLevel.Warning));
    }

    [Fact]
    public void AView_IsCreatedForTheServer_OnEveryVisit_NeverCached()
    {
        var host = Host(ShellContributions.Empty.WithServerPages([Page("a.page")]));
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        Assert.True(host.TryCreateServerPage("a.page", first, out var entry, out var one));
        Assert.True(host.TryCreateServerPage("a.page", second, out _, out var two));
        Assert.True(host.TryCreateServerPage("a.page", first, out _, out var three));

        Assert.Equal("a.page", entry.Id);
        Assert.Equal(first, Assert.IsType<View>(one).ServerId);
        Assert.Equal(second, Assert.IsType<View>(two).ServerId);
        Assert.NotSame(one, three);
    }

    [Fact]
    public void AFactoryThatThrows_OrGivesNoShowableView_OpensNothing_LoggedByIdAndTypeOnly()
    {
        var logger = new RecordingLogger();
        var host = Host(ShellContributions.Empty.WithServerPages([
            Page("a.page", factory: _ => throw new InvalidOperationException("secret detail")),
            Page("b.page", factory: _ => "not a view"),
            Page("c.page", factory: _ => null!),
        ]), logger);

        Assert.False(host.TryCreateServerPage("a.page", Guid.NewGuid(), out _, out _));
        Assert.False(host.TryCreateServerPage("b.page", Guid.NewGuid(), out _, out _));
        Assert.False(host.TryCreateServerPage("c.page", Guid.NewGuid(), out _, out _));

        Assert.Equal(["a.page", "b.page", "c.page"], host.ServerPageEntries.Select(entry => entry.Id)); // the rows stay
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Error
            && entry.Message.Contains("a.page", StringComparison.Ordinal)
            && entry.Message.Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("b.page", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("c.page", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Entries, entry => entry.Message.Contains("secret detail", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- navigation

    [Fact]
    public async Task OpeningAPage_ShowsTheShellsPage_ForThatServer_WithItsViewAndTitle()
    {
        var world = await World.CreateAsync(ShellContributions.Empty.WithServerPages([Page("a.page")]));
        var id = world.Fleet.IdOf("web");
        world.Navigation.GoToServerDetail(id, ServerDetailOrigin.Servers);

        Assert.Single(world.DetailViews).ViewModel.OpenServerPage("a.page");

        var page = Assert.Single(world.PageViews);
        Assert.Same(page, world.Host.Content);
        Assert.True(page.WasContentAtLoad, "the page must be the frame content before Load runs");
        Assert.Equal(NavigationDestination.ServerPage, world.Navigation.CurrentDestination);
        Assert.Equal(id, page.ServerId);
        Assert.Equal("web", page.ServerName);
        Assert.Equal("Title of TitleKey.a.page", page.Entry!.Title);
        Assert.Equal(id, Assert.IsType<View>(page.View).ServerId);
        Assert.True(world.DetailViews[0].Disposed); // the detail page it replaced is released
    }

    [Fact]
    public async Task APageThatAsks_NamesTheServerInItsHeading_AndKeepsHistoricoSelected_UntilTheUserLeaves()
    {
        var history = new ServerPage("a.page", 0, "TitleKey.a.page", serverId => new View(serverId))
        {
            TitleNamesServer = true,
            SidebarEntry = ServerPageSidebarEntry.History,
        };
        var world = await World.CreateAsync(ShellContributions.Empty.WithServerPages([history, Page("b.page", 1)]));
        using var shell = new ShellViewModel(world.Navigation);
        var seen = new List<ShellDestination?>();
        world.Navigation.Navigated += (_, _) => seen.Add(shell.SelectedDestination);
        var id = world.Fleet.IdOf("web");
        world.Navigation.GoToServerDetail(id, ServerDetailOrigin.Servers);

        world.DetailViews[0].ViewModel.OpenServerPage("a.page");

        var entry = Assert.Single(world.PageViews).Entry!;
        Assert.Equal("Title of TitleKey.a.page · web", entry.HeadingFor("web"));
        Assert.Equal("Title of TitleKey.a.page", entry.Title); // the way back and the row keep the title alone
        Assert.Equal(ShellDestination.History, shell.SelectedDestination);
        Assert.Equal(ShellDestination.History, seen[^1]); // already right when the sidebar is told

        world.PageViews[0].Back();
        Assert.Equal(ShellDestination.Servers, shell.SelectedDestination);
        Assert.Equal(ServerPageSidebarEntry.Servers, world.Navigation.CurrentServerPageSidebarEntry);

        world.DetailViews[^1].ViewModel.OpenServerPage("b.page");
        Assert.Equal("Title of TitleKey.b.page", world.PageViews[^1].Entry!.HeadingFor("web"));
        Assert.Equal(ShellDestination.Servers, shell.SelectedDestination);
    }

    [Theory]
    [InlineData(null, ServerPageHeading.TitleThenServer)]
    [InlineData(" ", ServerPageHeading.TitleThenServer)]
    [InlineData(null, ServerPageHeading.ServerThenTitle)]
    [InlineData(" ", ServerPageHeading.ServerThenTitle)]
    public void ABlankServerName_LeavesTheHeadingAsTheTitle(string? name, ServerPageHeading heading) =>
        Assert.Equal("Title", new ServerPageEntry("a.page", "Title", null, null, heading).HeadingFor(name));

    [Theory]
    [InlineData(ServerPageHeading.Title, "Containers", true)]
    [InlineData(ServerPageHeading.TitleThenServer, "Containers · prod-web-01", true)]
    [InlineData(ServerPageHeading.ServerThenTitle, "prod-web-01 · Containers", true)]
    [InlineData(ServerPageHeading.OwnedByPage, "Containers", false)]
    public void TheHeading_IsDrawnAsThePageAsks(ServerPageHeading heading, string expected, bool shellDraws)
    {
        var entry = new ServerPageEntry("a.page", "Containers", null, null, heading);

        Assert.Equal(expected, entry.HeadingFor("prod-web-01"));
        Assert.Equal(shellDraws, entry.ShellDrawsHeading);
    }

    // ---------------------------------------------------------------- the inner way back (ServerPageBackTarget)

    [Fact]
    public void APageThatOwnsItsHeading_ShowsItsInnerWayBack_WhileSet_AndTheServerOnceCleared()
    {
        var entry = new ServerPageEntry("a.page", "Containers", null, null, ServerPageHeading.OwnedByPage);
        var target = new ServerPageBackTarget();

        Assert.Null(entry.InnerBackLabel(target));

        target.Set("List", () => { });
        Assert.Equal("List", entry.InnerBackLabel(target));

        target.Clear();
        Assert.Null(entry.InnerBackLabel(target));
        Assert.Null(entry.InnerBackLabel(null));
    }

    [Theory]
    [InlineData(ServerPageHeading.Title)]
    [InlineData(ServerPageHeading.TitleThenServer)]
    [InlineData(ServerPageHeading.ServerThenTitle)]
    public void APageWhoseHeadingTheShellDraws_KeepsTheWayBackToTheServer(ServerPageHeading heading)
    {
        var entry = new ServerPageEntry("a.page", "Containers", null, null, heading);
        var target = new ServerPageBackTarget();
        target.Set("List", () => { });

        Assert.Null(entry.InnerBackLabel(target));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankLabel_KeepsTheWayBackToTheServer(string? label)
    {
        var entry = new ServerPageEntry("a.page", "Containers", null, null, ServerPageHeading.OwnedByPage);
        var target = new ServerPageBackTarget();
        target.Set("List", () => { });

        target.Set(label, () => { });

        Assert.Null(entry.InnerBackLabel(target));
    }

    [Fact]
    public void AWayBackThatThrows_GivesTheWayBackToTheServerBack()
    {
        var entry = new ServerPageEntry("a.page", "Containers", null, null, ServerPageHeading.OwnedByPage);
        var target = new ServerPageBackTarget();
        target.Set("List", () => throw new InvalidOperationException());

        Assert.False(target.TryInvoke(out var failure));

        Assert.NotNull(failure);
        Assert.Null(entry.InnerBackLabel(target));
    }

    [Fact]
    public void TheShellsPage_ShowsOneWayBackAtATime_AndFallsBackToTheServer()
    {
        var xaml = AppSourceTree.LoadXaml("Views/ServerExtensionPage.xaml");
        var code = AppSourceTree.CodeWithoutComments("Views/ServerExtensionPage.xaml.cs");

        // The inner way back is the History detail's one-level back button, collapsed until the page sets a target.
        var back = xaml.Descendants().Single(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "InnerBack"));
        Assert.Equal("Button", back.Name.LocalName);
        Assert.Equal("Collapsed", (string?)back.Attribute("Visibility"));
        Assert.Equal("OnInnerBackClick", (string?)back.Attribute("Click"));
        Assert.Equal("{StaticResource SaBreadcrumbParentButtonStyle}", (string?)back.Attribute("Style"));
        Assert.Contains(back.Descendants(), e => e.Name.LocalName == "TextBlock" && e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "InnerBackText"));

        // Only a page that draws its own heading, only through the optional contract; read once, never fatal.
        var attach = Between(code, "private void AttachBackTarget(", "private void DetachBackTarget(");
        Assert.Contains("if (page.ShellDrawsHeading || view is not IServerPageBackTargetOwner owner)", attach);
        Assert.Contains("_backTarget = owner.BackTarget;", attach);
        Assert.Contains("catch (Exception exception)", attach);
        Assert.Contains("_backTarget.Changed += OnBackTargetChanged;", attach);
        Assert.Contains("_backTarget.HeadingFocusRequested += OnHeadingFocusRequested;", attach);
        Assert.Contains("AttachBackTarget(page, view);", code);

        // One way back at a time, from the one rule (ServerPageEntry.InnerBackLabel).
        var show = Between(code, "private void ShowWayBack()", "private void OnBackTargetChanged(");
        Assert.Contains("var label = _page?.InnerBackLabel(_backTarget);", show);
        Assert.Contains("InnerBack.Visibility = label is null ? Visibility.Collapsed : Visibility.Visible;", show);
        Assert.Contains("Breadcrumb.Visibility = label is null ? Visibility.Visible : Visibility.Collapsed;", show);
        Assert.Contains("AutomationProperties.SetName(InnerBack, label ?? string.Empty);", show);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(code, @"Breadcrumb\.Visibility\s*="));

        // The inner way back runs the page's own action; a failure is logged and the breadcrumb comes back. The breadcrumb
        // itself still returns to the server, through navigation.
        var click = Between(code, "private void OnInnerBackClick(", "\n}");
        Assert.Contains("target.TryInvoke(out var failure)", click);
        Assert.Contains("_logger.LogError(", click);
        Assert.Contains("ShowWayBack();", click);
        Assert.DoesNotContain("_navigation", click);
        Assert.Contains("private void OnBreadcrumbParentInvoked(object? sender, EventArgs e) => _navigation.ReturnToServerDetail(_serverId);", code);

        // Navigation replacing the page lets the target go.
        var dispose = Between(code, "public void Dispose()", "private void AttachBackTarget(");
        Assert.Contains("DetachBackTarget();", dispose);
        var detach = Between(code, "private void DetachBackTarget(", "private void ShowWayBack()");
        Assert.Contains("_backTarget.Changed -= OnBackTargetChanged;", detach);
        Assert.Contains("_backTarget.HeadingFocusRequested -= OnHeadingFocusRequested;", detach);
    }

    [Fact]
    public void AStateChange_MovesTheFocusToTheCurrentHeading_ThroughTheShellsHeadingPath()
    {
        // The same FocusHeading/Wrap path as on open (a plain level 1 TextBlock goes into a host), forced past the sidebar
        // rule because the change comes from inside the page, and skipping the collapsed state's heading. Pinned by source;
        // the focus at run time is the Windows QA's.
        var code = AppSourceTree.CodeWithoutComments("Views/ServerExtensionPage.xaml.cs");
        var request = Between(code, "private void OnHeadingFocusRequested(", "private void OnUiThread(");
        Assert.Contains("ShellPageFocus.FocusHeading(this, force: true, visibleOnly: true)", request);
        Assert.Contains("DispatcherQueuePriority.Low", request);
        // Opening the page is unchanged.
        Assert.Contains("ShellPageFocus.FocusHeading(this));", code);

        var focus = AppSourceTree.CodeWithoutComments("Views/ShellPageFocus.cs");
        Assert.Contains("public static void FocusHeading(Page page, bool force = false, bool visibleOnly = false)", focus);
        Assert.Contains("public static FrameworkElement? FindHeading(DependencyObject root, bool visibleOnly = false)", focus);
        Assert.Contains("if (visibleOnly && root is UIElement { Visibility: Visibility.Collapsed }) return null;", focus);
        Assert.Contains("FindHeading(VisualTreeHelper.GetChild(root,i), visibleOnly)", focus);
    }

    [Fact]
    public void AHeadingAlreadyWrapped_WhoseTextThePageCollapses_IsSkipped_SoTheEmptyHostIsNeverFocused()
    {
        // Wrap moves the level 1 mark onto the host and leaves the page's TextBlock with its own Visibility. A page that then
        // collapses that TextBlock to switch state keeps the host visible: the visibleOnly path must skip that host, and do it
        // before the level 1 check returns it. Pinned by source; the focus at run time is the Windows QA's.
        var focus = AppSourceTree.CodeWithoutComments("Views/ShellPageFocus.cs");
        var find = Between(focus, "public static FrameworkElement? FindHeading(", "\n}");
        const string skipHost = "if (visibleOnly && root is SaHeadingHost { Content: UIElement { Visibility: Visibility.Collapsed } }) return null;";
        Assert.Contains(skipHost, find);
        Assert.True(
            find.IndexOf(skipHost, StringComparison.Ordinal) < find.IndexOf("AutomationHeadingLevel.Level1", StringComparison.Ordinal),
            "the collapsed host must be skipped before the level 1 check can return it");
        // The open path stays as it was: without visibleOnly, nothing is skipped.
        Assert.Contains("var found = FindHeading(page, visibleOnly);", focus);
    }

    [Fact]
    public void AFocusRequestStillQueued_WhenThePageIsReplaced_DoesNothing()
    {
        // Dispose lets the target go (_backTarget is null); a request queued before that must not move the focus.
        var code = AppSourceTree.CodeWithoutComments("Views/ServerExtensionPage.xaml.cs");
        var request = Between(code, "private void OnHeadingFocusRequested(", "private void OnUiThread(");
        var guard = request.IndexOf("if (_backTarget is null)", StringComparison.Ordinal);
        Assert.True(guard >= 0, "the queued focus callback must check the target first");
        Assert.True(guard < request.IndexOf("ShellPageFocus.FocusHeading(", StringComparison.Ordinal));
        Assert.True(request.IndexOf("DispatcherQueue.TryEnqueue(", StringComparison.Ordinal) < guard, "the check runs inside the queued callback");
        var detach = Between(code, "private void DetachBackTarget(", "private void ShowWayBack()");
        Assert.Contains("_backTarget = null;", detach);
    }

    private static string Between(string code, string start, string end)
    {
        var from = code.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"'{start}' not found");
        var to = code.IndexOf(end, from + start.Length, StringComparison.Ordinal);
        Assert.True(to > from, $"'{end}' not found after '{start}'");
        return code[from..to];
    }

    [Fact]
    public void TheHost_CarriesEachPagesHeading_AndDrawsAnUndefinedOneAsTheTitle()
    {
        var host = Host(ShellContributions.Empty.WithServerPages(
        [
            Page("a.page", 0),
            new ServerPage("b.page", 1, "TitleKey.b.page", serverId => new View(serverId)) { Heading = ServerPageHeading.ServerThenTitle },
            new ServerPage("c.page", 2, "TitleKey.c.page", serverId => new View(serverId)) { Heading = ServerPageHeading.OwnedByPage },
            new ServerPage("d.page", 3, "TitleKey.d.page", serverId => new View(serverId)) { TitleNamesServer = true },
            new ServerPage("e.page", 4, "TitleKey.e.page", serverId => new View(serverId)) { Heading = (ServerPageHeading)42 },
        ]));

        Assert.Equal(
            [ServerPageHeading.Title, ServerPageHeading.ServerThenTitle, ServerPageHeading.OwnedByPage, ServerPageHeading.TitleThenServer, ServerPageHeading.Title],
            host.ServerPageEntries.Select(entry => entry.Heading));
        Assert.Equal("web · Title of TitleKey.b.page", host.ServerPageEntries[1].HeadingFor("web"));
        Assert.Equal("Title of TitleKey.e.page", host.ServerPageEntries[4].HeadingFor("web"));
        Assert.True(host.ServerPageEntries[4].ShellDrawsHeading);
    }

    [Fact]
    public async Task TheWayBack_IsThatServersDetailPage_WithItsOrigin_AndFocusReturnsToTheRow()
    {
        var world = await World.CreateAsync(ShellContributions.Empty.WithServerPages([Page("a.page")]));
        var id = world.Fleet.IdOf("web");
        world.Navigation.GoToServerDetail(id, ServerDetailOrigin.Overview);
        world.DetailViews[0].ViewModel.OpenServerPage("a.page");
        var page = Assert.Single(world.PageViews);

        page.Back(); // the "‹ server" breadcrumb

        Assert.True(page.Disposed);
        var back = world.DetailViews[^1];
        Assert.Equal(2, world.DetailViews.Count);
        Assert.Same(back, world.Host.Content);
        Assert.Equal(NavigationDestination.Detail, world.Navigation.CurrentDestination);
        Assert.Equal(id, back.ViewModel.Card?.Server.Id);
        Assert.Equal(ServerDetailOrigin.Overview, back.ViewModel.Origin); // never Settings, never the overview by default
        Assert.Equal(ServerDetailReturnTarget.ServerPage, back.ViewModel.TakeReturnFocus(out var pageId));
        Assert.Equal("a.page", pageId);
        Assert.Equal(ServerDetailReturnTarget.None, back.ViewModel.TakeReturnFocus(out _)); // once
    }

    [Fact]
    public async Task TheWayBack_ForAServerThatIsGone_LandsOnItsRememberedOrigin()
    {
        var world = await World.CreateAsync(ShellContributions.Empty.WithServerPages([Page("a.page")]));
        var id = world.Fleet.IdOf("web");
        world.Navigation.GoToServerDetail(id, ServerDetailOrigin.Servers);
        world.DetailViews[0].ViewModel.OpenServerPage("a.page");
        world.Dashboard.VisibleServers.Remove(world.Dashboard.VisibleServers.Single(card => card.Server.Id == id));

        Assert.Single(world.PageViews).Back();

        Assert.Equal(typeof(ServersPage), Assert.IsType<PageSentinel>(world.Host.Content).PageType); // its remembered origin
    }

    [Fact]
    public async Task AServerNoLongerListed_NeverGetsThePage_AndNoFactoryRuns()
    {
        var calls = 0;
        var world = await World.CreateAsync(ShellContributions.Empty.WithServerPages([Page("a.page", factory: id => { calls++; return new View(id); })]));

        world.Navigation.GoToServerPage("a.page", Guid.NewGuid(), "gone");

        Assert.Empty(world.PageViews);
        Assert.Equal(0, calls);
        Assert.Equal(typeof(DashboardPage), Assert.IsType<PageSentinel>(world.Host.Content).PageType);
    }

    [Fact]
    public async Task AFactoryThatFails_LeavesTheUserOnTheDetailPage()
    {
        var world = await World.CreateAsync(ShellContributions.Empty.WithServerPages([Page("a.page", factory: _ => throw new InvalidOperationException())]));
        world.Navigation.GoToServerDetail(world.Fleet.IdOf("web"), ServerDetailOrigin.Servers);
        var detail = Assert.Single(world.DetailViews);

        detail.ViewModel.OpenServerPage("a.page");

        Assert.Same(detail, world.Host.Content);
        Assert.False(detail.Disposed);
        Assert.Equal(NavigationDestination.Detail, world.Navigation.CurrentDestination);
        Assert.Empty(world.PageViews);
        Assert.Equal(ServerDetailReturnTarget.None, detail.ViewModel.TakeReturnFocus(out _)); // no row memory pending
    }

    [Fact]
    public async Task AnOpeningThatNeverLands_LeavesNoRowMemory_ForTheNextDetailPageOfThatServer()
    {
        var world = await World.CreateAsync(ShellContributions.Empty.WithServerPages([Page("a.page", factory: _ => throw new InvalidOperationException())]));
        var id = world.Fleet.IdOf("web");
        world.Navigation.GoToServerDetail(id, ServerDetailOrigin.Servers);
        world.DetailViews[0].ViewModel.OpenServerPage("a.page");

        world.Navigation.GoToServers();
        world.Navigation.GoToServerDetail(id, ServerDetailOrigin.Servers);

        Assert.Equal(2, world.DetailViews.Count);
        Assert.Equal(ServerDetailReturnTarget.None, world.DetailViews[^1].ViewModel.TakeReturnFocus(out _));
    }

    [Fact]
    public async Task AnExitTheGuardRefuses_LeavesTheUserOnTheDetailPage_WithNoRowMemory()
    {
        var world = await World.CreateAsync(ShellContributions.Empty.WithServerPages([Page("a.page")]));
        world.DetailExitAnswer = false;
        world.Navigation.GoToServerDetail(world.Fleet.IdOf("web"), ServerDetailOrigin.Servers);
        var detail = Assert.Single(world.DetailViews);

        detail.ViewModel.OpenServerPage("a.page");

        Assert.Same(detail, world.Host.Content);
        Assert.Equal(NavigationDestination.Detail, world.Navigation.CurrentDestination);
        Assert.Empty(world.PageViews);
        Assert.Equal(ServerDetailReturnTarget.None, detail.ViewModel.TakeReturnFocus(out _));
    }

    [Fact]
    public async Task AnExitTheGuardAccepts_OpensThePage_AndBackRefocusesTheRow()
    {
        var world = await World.CreateAsync(ShellContributions.Empty.WithServerPages([Page("a.page")]));
        world.DetailExitAnswer = true;
        var id = world.Fleet.IdOf("web");
        world.Navigation.GoToServerDetail(id, ServerDetailOrigin.Servers);

        Assert.Single(world.DetailViews).ViewModel.OpenServerPage("a.page");
        Assert.Single(world.PageViews).Back();

        Assert.Equal(ServerDetailReturnTarget.ServerPage, world.DetailViews[^1].ViewModel.TakeReturnFocus(out var pageId));
        Assert.Equal("a.page", pageId);
    }

    [Fact]
    public async Task OpeningThePageAlreadyShown_DoesNothing_ButAnotherServersPageOpens()
    {
        var world = await World.CreateAsync(ShellContributions.Empty.WithServerPages([Page("a.page")]));
        var web = world.Fleet.IdOf("web");
        var other = world.Fleet.IdOf("later");
        world.Navigation.GoToServerPage("a.page", web, "web");
        var shown = world.Host.Content;
        var navigated = 0;
        world.Navigation.Navigated += (_, _) => navigated++;

        world.Navigation.GoToServerPage("a.page", web, "web");
        Assert.Same(shown, world.Host.Content);
        Assert.Equal(0, navigated);

        world.Navigation.GoToServerPage("a.page", other, "later");
        Assert.Equal(2, world.PageViews.Count);
        Assert.Equal(other, world.PageViews[^1].ServerId);
        Assert.True(world.PageViews[0].Disposed);
    }

    [Fact]
    public async Task LeavingThePage_ThenComingBack_BuildsAFreshPageAndView()
    {
        var world = await World.CreateAsync(ShellContributions.Empty.WithServerPages([Page("a.page")]));
        var web = world.Fleet.IdOf("web");
        world.Navigation.GoToServerPage("a.page", web, "web");
        world.Navigation.GoToSettings();
        world.Navigation.GoToServerPage("a.page", web, "web");

        Assert.Equal(2, world.PageViews.Count);
        Assert.NotSame(world.PageViews[0].View, world.PageViews[1].View);
        Assert.Same(world.PageViews[1], world.Host.Content);
    }

    // ---------------------------------------------------------------- the real page and the real detail page

    [Fact]
    public void TheShellsPage_DrawsTheWayBackToTheServer_AndTheTitle_FromExistingPieces()
    {
        var xaml = AppSourceTree.LoadXaml("Views/ServerExtensionPage.xaml");
        var code = AppSourceTree.CodeWithoutComments("Views/ServerExtensionPage.xaml.cs");

        Assert.Contains(xaml.Descendants(), e => e.Name.LocalName == "SaBreadcrumb" && (string?)e.Attribute("ParentInvoked") == "OnBreadcrumbParentInvoked");
        Assert.Contains(xaml.Descendants(), e => e.Name.LocalName == "SaHeadingHost" && (string?)e.Attribute("AutomationProperties.HeadingLevel") == "Level1");
        Assert.Contains("_navigation.ReturnToServerDetail(_serverId)", code, StringComparison.Ordinal);
        Assert.Contains("Breadcrumb.ParentText = serverName;", code, StringComparison.Ordinal);
        Assert.Contains("PageTitle.Text = page.HeadingFor(serverName);", code, StringComparison.Ordinal);
        // A page that draws its own header (OwnedByPage) shows a single one: the shell's heading leaves the tree, so the
        // focus on open finds the view's level 1 heading, and the way back stays.
        Assert.Contains(xaml.Descendants(), e => e.Name.LocalName == "SaHeadingHost" && e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "PageHeading"));
        Assert.Contains("if (!page.ShellDrawsHeading)", code, StringComparison.Ordinal);
        Assert.Contains("PageRoot.Children.Remove(PageHeading);", code, StringComparison.Ordinal);
        // The breadcrumb is hidden only while the page's inner way back stands in for it (ShowWayBack), never for OwnedByPage.
        Assert.DoesNotContain("Breadcrumb.Visibility", code[code.IndexOf("public void Load(", StringComparison.Ordinal)..code.IndexOf("public void Dispose()", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.True(typeof(IDisposable).IsAssignableFrom(typeof(ServerExtensionPage)));
        Assert.DoesNotContain("Unloaded", code, StringComparison.Ordinal); // a theme remount keeps the module's view
        Assert.True(typeof(IServerPageView).IsAssignableFrom(typeof(ServerExtensionPage)));
    }

    [Fact]
    public void TheDetailPage_AddsOneRowPerPage_ToTheExploreCard_AndOnlyOpensThroughTheViewModel()
    {
        var code = AppSourceTree.CodeWithoutComments("Views/ServerDetailPage.xaml.cs");
        var start = code.IndexOf("private void AddServerPageRows(", StringComparison.Ordinal);
        var body = code[start..code.IndexOf("\n    }", start, StringComparison.Ordinal)];

        Assert.Contains("foreach (var page in _contributions.ServerPageEntries)", body, StringComparison.Ordinal);
        Assert.Contains("Variant = SaListRowVariant.Rich", body, StringComparison.Ordinal);
        Assert.Contains("row.Click += (_, _) => ViewModel.OpenServerPage(id);", body, StringComparison.Ordinal);
        Assert.Contains("ExploreRows.Children.Add(row);", body, StringComparison.Ordinal);
        Assert.DoesNotContain("CreateView", body, StringComparison.Ordinal); // no module code runs on the detail page

        // The Explore card itself is unchanged: its two built-in rows, in order.
        var xaml = AppSourceTree.LoadXaml("Views/ServerDetailPage.xaml");
        var rows = xaml.Descendants().Single(e => (string?)e.Attribute(AppSourceTree.Xaml + "Name") == "ExploreRows")
            .Elements().Where(e => e.Name.LocalName == "SaListRow")
            .Select(e => (string?)e.Attribute(AppSourceTree.Xaml + "Name"));
        Assert.Equal(["HistoryRow", "WorkloadsRow"], rows);
    }

    [Theory]
    [InlineData(SaListRowVariant.Rich, "Detail", true)]
    [InlineData(SaListRowVariant.Rich, "", false)] // a page row with no detail: one line, never an empty second one
    [InlineData(SaListRowVariant.Rich, null, false)]
    [InlineData(SaListRowVariant.Simple, "Detail", false)]
    public void ARichRow_ShowsItsSecondLine_OnlyWithText(SaListRowVariant variant, string? detail, bool shown) =>
        Assert.Equal(shown, SaListRowRules.ShowsDetail(variant, detail));

    // ---------------------------------------------------------------- the world

    private sealed class World
    {
        private Ui4TestKit.Harness _kit = null!;

        public Ui4TestKit.Fleet Fleet { get; private init; } = null!;

        public NavigationService Navigation { get; private set; } = null!;

        public NavigationServiceUi4Tests.RecordingHost Host { get; } = new();

        public List<RecordingDetailView> DetailViews { get; } = [];

        public List<RecordingPageView> PageViews { get; } = [];

        public ServerDetailReturnFocus ReturnFocus { get; } = new();

        /// <summary>When set, detail pages created from now on are exit guards answering this at once.</summary>
        public bool? DetailExitAnswer { get; set; }

        public DashboardViewModel Dashboard => _kit.Dashboard;

        public static async Task<World> CreateAsync(ShellContributions contributions)
        {
            var fleet = new Ui4TestKit.Fleet()
                .Add("web", ServerHealth.Healthy, 10, 20, 30)
                .Add("later", ServerHealth.Healthy, 10, 20, 30);
            var world = new World { Fleet = fleet };
            DashboardViewModel? dashboard = null;
            var services = new ServiceCollection();
            services.AddSingleton(_ => dashboard!);
            services.AddSingleton(Host(contributions));
            var provider = services.BuildServiceProvider();
            world.Navigation = new NavigationService(provider, NullLogger<NavigationService>.Instance, world.CreatePage);
            world.Navigation.Initialize(world.Host);
            world._kit = Ui4TestKit.Create(fleet, navigationOverride: world.Navigation);
            dashboard = world._kit.Dashboard;
            await dashboard.LoadAsync();
            return world;
        }

        private object CreatePage(Type type)
        {
            if (type == typeof(ServerDetailPage))
            {
                var viewModel = new ServerDetailViewModel(Dashboard, Navigation, new FakeLocalizationService(), returnFocus: ReturnFocus);
                var view = DetailExitAnswer is { } answer ? new GuardedDetailView(viewModel, answer) : new RecordingDetailView(viewModel);
                DetailViews.Add(view);
                return view;
            }

            if (type == typeof(ServerExtensionPage))
            {
                var page = new RecordingPageView(this);
                PageViews.Add(page);
                return page;
            }

            return new PageSentinel(type);
        }
    }

    private sealed class PageSentinel(Type pageType) : IDisposable
    {
        public Type PageType { get; } = pageType;

        public void Dispose()
        {
        }
    }

    private class RecordingDetailView(ServerDetailViewModel viewModel) : IServerDetailView, IDisposable
    {
        public ServerDetailViewModel ViewModel { get; } = viewModel;

        public bool Disposed { get; private set; }

        public void Load(Guid serverId, ServerDetailOrigin origin) => ViewModel.Load(serverId, origin);

        public void Dispose()
        {
            Disposed = true;
            ViewModel.Dispose();
        }
    }

    private sealed class GuardedDetailView(ServerDetailViewModel viewModel, bool answer) : RecordingDetailView(viewModel), INavigationExitGuard
    {
        public Task<bool> ConfirmLeaveAsync() => Task.FromResult(answer);
    }

    /// <summary>Stands in for <see cref="ServerExtensionPage"/>: records what it was given; Back is its breadcrumb.</summary>
    private sealed class RecordingPageView(World world) : IServerPageView, IDisposable
    {
        public Guid ServerId { get; private set; }

        public string? ServerName { get; private set; }

        public ServerPageEntry? Entry { get; private set; }

        public object? View { get; private set; }

        public bool WasContentAtLoad { get; private set; }

        public bool Disposed { get; private set; }

        public void Load(Guid serverId, string serverName, ServerPageEntry page, object view)
        {
            WasContentAtLoad = ReferenceEquals(world.Host.Content, this);
            ServerId = serverId;
            ServerName = serverName;
            Entry = page;
            View = view;
        }

        public void Back() => world.Navigation.ReturnToServerDetail(ServerId);

        public void Dispose() => Disposed = true;
    }
}
