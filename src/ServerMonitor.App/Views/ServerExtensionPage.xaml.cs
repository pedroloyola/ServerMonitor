using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using ServerMonitor.App.Services;
using ServerMonitor.Features;

namespace ServerMonitor.App.Views;

/// <summary>
/// M16: the shell's page around a contributed server page (<see cref="ServerMonitor.Features.ServerPage"/>). Fresh per
/// visit. The shell draws the way back ("‹ server", to that server's detail page, through navigation like every way back)
/// and the title (unless the page draws its own, <see cref="ServerMonitor.Features.ServerPageHeading.OwnedByPage"/>); the
/// module's view, created for this visit, goes below. The module never navigates.
/// <para>
/// A page that draws its own heading may also give a way back for its inner state
/// (<see cref="IServerPageBackTargetOwner"/>): while it sets one, "‹ label" runs the page's own action in place of the
/// breadcrumb, and the page can ask for the focus on its current level 1 heading when it changes state. A blank label or an
/// action that throws leaves the breadcrumb.
/// </para>
/// </summary>
public sealed partial class ServerExtensionPage : Page, IServerPageView, IDisposable
{
    private readonly INavigationService _navigation;
    private readonly ILogger<ServerExtensionPage> _logger;
    private Guid _serverId;
    private ServerPageEntry? _page;
    private ServerPageBackTarget? _backTarget;

    public ServerExtensionPage(INavigationService navigation, ILogger<ServerExtensionPage> logger)
    {
        InitializeComponent();
        _navigation = navigation;
        _logger = logger;
        Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => ShellPageFocus.FocusHeading(this));

        // Released only when navigation replaces this page (it disposes the page it replaces), never on Unloaded: a
        // theme change remounts the page in place, and the module's view must survive that.
    }

    public void Load(Guid serverId, string serverName, ServerPageEntry page, object view)
    {
        ArgumentNullException.ThrowIfNull(page);
        _serverId = serverId;
        _page = page;
        Breadcrumb.ParentText = serverName;
        Breadcrumb.CurrentText = page.Title;
        PageTitle.Text = page.HeadingFor(serverName);
        if (!page.ShellDrawsHeading)
        {
            // The module's view draws the page's only header. The shell's heading leaves the tree, not just the layout,
            // so the focus on open goes to the view's level 1 heading instead of a collapsed one.
            PageRoot.Children.Remove(PageHeading);
        }

        ModuleContent.Children.Clear();
        try
        {
            ModuleContent.Children.Add((UIElement)view);
        }
        catch (Exception exception)
        {
            // Never fatal: the page keeps its way back, without the module's view.
            _logger.LogError(
                "A contributed server page's view could not be placed. Id: {Id}. Exception type: {ExceptionType}.",
                page.Id, exception.GetType().Name);
            return;
        }

        AttachBackTarget(page, view);
    }

    /// <summary>Lets the module's view go with the page (it releases what it holds on its own Unloaded). Idempotent.
    /// Called by navigation when it replaces this page.</summary>
    public void Dispose()
    {
        DetachBackTarget();
        ModuleContent.Children.Clear();
    }

    private void AttachBackTarget(ServerPageEntry page, object view)
    {
        DetachBackTarget();
        if (page.ShellDrawsHeading || view is not IServerPageBackTargetOwner owner)
        {
            return;
        }

        try
        {
            _backTarget = owner.BackTarget;
        }
        catch (Exception exception)
        {
            // Never fatal: the page keeps the breadcrumb.
            _logger.LogError(
                "A contributed server page's back target could not be read. Id: {Id}. Exception type: {ExceptionType}.",
                page.Id, exception.GetType().Name);
            return;
        }

        if (_backTarget is null)
        {
            return;
        }

        _backTarget.Changed += OnBackTargetChanged;
        _backTarget.HeadingFocusRequested += OnHeadingFocusRequested;
        ShowWayBack();
    }

    private void DetachBackTarget()
    {
        if (_backTarget is null)
        {
            return;
        }

        _backTarget.Changed -= OnBackTargetChanged;
        _backTarget.HeadingFocusRequested -= OnHeadingFocusRequested;
        _backTarget = null;
    }

    /// <summary>One way back at a time: the breadcrumb ("‹ server"), or the page's inner one ("‹ label").</summary>
    private void ShowWayBack()
    {
        var label = _page?.InnerBackLabel(_backTarget);
        InnerBackText.Text = label ?? string.Empty;
        AutomationProperties.SetName(InnerBack, label ?? string.Empty);
        InnerBack.Visibility = label is null ? Visibility.Collapsed : Visibility.Visible;
        Breadcrumb.Visibility = label is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnBackTargetChanged(object? sender, EventArgs e) => OnUiThread(() => ShowWayBack());

    /// <summary>The page changed state: the focus goes to its current level 1 heading, through the same path as on open.
    /// A request still queued when navigation replaces the page (the target is gone) does nothing.</summary>
    private void OnHeadingFocusRequested(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_backTarget is null)
            {
                return;
            }

            ShellPageFocus.FocusHeading(this, force: true, visibleOnly: true);
        });

    private void OnUiThread(Action action)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            action();
        }
        else
        {
            DispatcherQueue.TryEnqueue(() => action());
        }
    }

    private void OnBreadcrumbParentInvoked(object? sender, EventArgs e) => _navigation.ReturnToServerDetail(_serverId);

    private void OnInnerBackClick(object sender, RoutedEventArgs e)
    {
        if (_backTarget is { } target && !target.TryInvoke(out var failure) && failure is not null)
        {
            // Never fatal: the target clears itself, so the breadcrumb comes back.
            _logger.LogError(
                "A contributed server page's way back failed. Id: {Id}. Exception type: {ExceptionType}.",
                _page?.Id, failure.GetType().Name);
        }

        ShowWayBack();
    }
}
