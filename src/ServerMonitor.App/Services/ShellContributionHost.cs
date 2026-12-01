using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using ServerMonitor.Features;

namespace ServerMonitor.App.Services;

/// <summary>A contribution whose view was created: what the shell shows for it.</summary>
/// <param name="Id">The contribution id, also its route.</param>
/// <param name="Title">The title, resolved from the contribution's resource key.</param>
/// <param name="View">The view its factory created (a page for a navigation entry, an element for a Settings section).</param>
/// <param name="IconPathData">The navigation entry's icon as path markup data, or null for the shell's generic icon.</param>
public sealed record RealizedShellContribution(string Id, string Title, object View, string? IconPathData = null);

/// <summary>
/// The row the shell draws for a server page (<see cref="ServerPage"/>) on a server's detail page: what is known before
/// the page is opened. No view: <see cref="ShellContributionHost.TryCreateServerPage"/> creates one per visit.
/// </summary>
/// <param name="Id">The server page id, also its route.</param>
/// <param name="Title">The title, resolved from the page's resource key (the row, the page and its way back).</param>
/// <param name="Detail">The row's second line, or null for none.</param>
/// <param name="IconPathData">The row's icon as path markup data, or null for the shell's generic icon.</param>
/// <param name="Heading">How the shell draws the page's heading (<see cref="ServerPage.Heading"/>); always a defined value.</param>
/// <param name="SidebarEntry">The sidebar entry selected while the page is open (<see cref="ServerPage.SidebarEntry"/>).</param>
public sealed record ServerPageEntry(
    string Id,
    string Title,
    string? Detail,
    string? IconPathData,
    ServerPageHeading Heading = ServerPageHeading.Title,
    ServerPageSidebarEntry SidebarEntry = ServerPageSidebarEntry.Servers)
{
    /// <summary>False when the page's view draws its own heading (<see cref="ServerPageHeading.OwnedByPage"/>): the shell
    /// then leaves its heading out and keeps only the way back.</summary>
    public bool ShellDrawsHeading => Heading != ServerPageHeading.OwnedByPage;

    /// <summary>The label of the inner way back the shell shows instead of "‹ server" (<see cref="ServerPageBackTarget"/>),
    /// or null for "‹ server": only for a page that draws its own heading, only while its target is set with a label that
    /// is not blank.</summary>
    public string? InnerBackLabel(ServerPageBackTarget? target) =>
        !ShellDrawsHeading && target is { IsSet: true, Label: { } label } && !string.IsNullOrWhiteSpace(label) ? label : null;

    /// <summary>The page's heading for <paramref name="serverName"/>: the title, "Title · server" or "server · Title" as the
    /// page asks; the title when the name is blank. A page that owns its heading gets the title (the shell does not
    /// draw it).</summary>
    public string HeadingFor(string? serverName)
    {
        if (string.IsNullOrWhiteSpace(serverName))
        {
            return Title;
        }

        return Heading switch
        {
            ServerPageHeading.TitleThenServer => $"{Title} · {serverName}",
            ServerPageHeading.ServerThenTitle => $"{serverName} · {Title}",
            _ => Title,
        };
    }
}

/// <summary>
/// A link the shell kept (<see cref="ShellLink"/>): its target is a page the shell shows. The current label and hint
/// are read through <see cref="ShellContributionHost.LabelOf"/> and <see cref="ShellContributionHost.HintOf"/>.
/// </summary>
public sealed class RealizedShellLink
{
    internal RealizedShellLink(ShellLink link, string title, string? iconPathData)
    {
        Id = link.Id;
        Placement = link.Placement;
        TargetId = link.TargetId;
        Title = title;
        IconPathData = iconPathData;
        Label = link.Label;
        Hint = link.Hint;
    }

    public string Id { get; }

    public ShellLinkPlacement Placement { get; }

    /// <summary>The page it opens (a navigation entry or an unlisted page the shell shows).</summary>
    public string TargetId { get; }

    /// <summary>The title from the resource key, or the neutral label: what is shown when the label provider gives nothing.</summary>
    public string Title { get; }

    public string? IconPathData { get; }

    internal Func<string>? Label { get; }

    internal Func<string>? Hint { get; }
}

/// <summary>
/// The user interface feature modules add to the shell (<see cref="ShellContribution"/>), turned into views.
/// <para>
/// Each kind is arranged once with <see cref="ShellContributionOrdering.Arrange"/> (the first of two equal ids wins,
/// an id that is one of the shell's own built-in ids is left out, then by order and id) and its views are created once,
/// on the UI thread, the first time the shell asks: the navigation when the sidebar binds, the Settings sections when
/// the Settings page is built. A factory that throws, or returns something the shell cannot show, removes that one
/// contribution and is logged; it never reaches the caller. With no contributions both sequences are exactly the
/// built-in ones, and nothing about the shell changes.
/// </para>
/// <para>
/// What the shell can show: a navigation entry's view must be a <see cref="Page"/>, because the shell re-mounts the page
/// in its frame when the theme changes; a Settings section's view may be any <see cref="FrameworkElement"/>, because it
/// lives inside the Settings page. Either must be new, with no parent: an element can be in one place only. A view is
/// placed through <see cref="TryAttach"/>, so a view that still fails when it is added is left out too.
/// </para>
/// <para>
/// A navigation entry's icon is parsed here too, inside the same isolation: icon data that is not valid path markup is
/// logged and replaced by the generic icon, so it never reaches the sidebar's icon, which converts it during layout.
/// </para>
/// <para>
/// Composition-supplied pages and links (filled by the composition root only, never by a module): an unlisted page is
/// realized like a navigation entry (a page with no parent), routed by id through <see cref="TryGetNavigationView"/> and
/// never listed; an id already taken by a navigation entry or a built-in destination is left out. A link is arranged with
/// the same rule, kept only when its target is a page realized here, and at most one link goes at the foot of the
/// navigation (the first; the rest are logged and left out). A link's label and hint are read through
/// <see cref="LabelOf"/> and <see cref="HintOf"/>, inside a try/catch, each time the shell shows it again
/// (<see cref="RefreshLinkText"/>).
/// </para>
/// <para>
/// Views are created once and kept for the life of the process, shown again on every visit and never disposed (see
/// <see cref="ShellContribution"/> for what that asks of a view).
/// </para>
/// <para>
/// A server page (M16, <see cref="ServerPage"/>) has a row on each server's detail page (<see cref="ServerPageEntries"/>)
/// and a view created per visit, for that server (<see cref="TryCreateServerPage"/>); the shell's own page around it
/// draws the way back to the server. Its view may be any element, like a server detail section's.
/// </para>
/// <para>
/// Only composed modules contribute (<see cref="FeatureComposition"/> applies the same gate as for their services),
/// so this type never decides who sees what: it only displays what composition kept.
/// </para>
/// </summary>
public sealed class ShellContributionHost
{
    /// <summary>The built-in navigation destinations, in display order (the sidebar's items).</summary>
    public static IReadOnlyList<string> BuiltInNavigationIds { get; } = ["overview", "servers", "history", "settings"];

    /// <summary>The built-in sections of the Settings page, in display order; contributed sections follow them.</summary>
    public static IReadOnlyList<string> BuiltInSettingsSectionIds { get; } = ["appearance", "monitoring", "window"];

    /// <summary>The built-in cards of a server's detail page; contributed sections follow them.</summary>
    public static IReadOnlyList<string> BuiltInServerDetailSectionIds { get; } = ["connection", "explore"];

    /// <summary>The built-in destination that always stays last; contributed entries go before it.</summary>
    private const string LastNavigationId = "settings";

    /// <summary>The neutral label shown, and logged, when a contribution's title resource is missing.</summary>
    internal const string UntitledResourceKey = "ShellContributionUntitled";

    /// <summary>The neutral label when even <see cref="UntitledResourceKey"/> cannot be read.</summary>
    internal const string UntitledFallback = "Untitled";

    private readonly ShellContributions _contributions;
    private readonly ILogger _logger;
    private readonly Func<string, string> _title;
    private readonly Func<object, bool> _canShowNavigationView;
    private readonly Func<object, bool> _canShowSectionView;
    private readonly Action<string> _validateIcon;
    private IReadOnlyList<RealizedShellContribution>? _navigationEntries;
    private IReadOnlyList<RealizedShellContribution>? _settingsSections;
    private IReadOnlyList<RealizedShellContribution>? _unlistedPages;
    private IReadOnlyList<RealizedShellLink>? _links;
    private IReadOnlyList<ServerDetailSection>? _arrangedServerDetailSections;
    private IReadOnlyList<ServerPage>? _arrangedServerPages;
    private IReadOnlyList<ServerPageEntry>? _serverPageEntries;
    private readonly HashSet<string> _failedLinkText = new(StringComparer.Ordinal);
    private readonly HashSet<string> _untitled = new(StringComparer.Ordinal);
    private bool _realizing;

    public ShellContributionHost(
        ShellContributions contributions,
        ILocalizationService localization,
        ILogger<ShellContributionHost> logger)
        : this(contributions, logger, localization.GetString, IsDisplayableNavigationView, IsDisplayableSectionView, ValidateIconPathData)
    {
    }

    /// <summary>TEST SEAM: the real arranging and realizing, with one view check for both kinds.</summary>
    internal ShellContributionHost(
        ShellContributions contributions,
        ILogger logger,
        Func<string, string> title,
        Func<object, bool> canShow)
        : this(contributions, logger, title, canShow, canShow)
    {
    }

    /// <summary>TEST SEAM: per-kind view checks; icons are taken as valid.</summary>
    internal ShellContributionHost(
        ShellContributions contributions,
        ILogger logger,
        Func<string, string> title,
        Func<object, bool> canShowNavigationView,
        Func<object, bool> canShowSectionView)
        : this(contributions, logger, title, canShowNavigationView, canShowSectionView, static _ => { })
    {
    }

    /// <summary>
    /// TEST SEAM: the real arranging and realizing over a title lookup, per-kind view checks and an icon check that
    /// throws on icon data it cannot parse.
    /// </summary>
    internal ShellContributionHost(
        ShellContributions contributions,
        ILogger logger,
        Func<string, string> title,
        Func<object, bool> canShowNavigationView,
        Func<object, bool> canShowSectionView,
        Action<string> validateIcon)
    {
        ArgumentNullException.ThrowIfNull(contributions);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(canShowNavigationView);
        ArgumentNullException.ThrowIfNull(canShowSectionView);
        ArgumentNullException.ThrowIfNull(validateIcon);
        _contributions = contributions;
        _logger = logger;
        _title = title;
        _canShowNavigationView = canShowNavigationView;
        _canShowSectionView = canShowSectionView;
        _validateIcon = validateIcon;
    }

    /// <summary>The type a navigation entry's view must be: what the shell re-mounts in its frame on a theme change.</summary>
    internal static Type NavigationViewType { get; } = typeof(Page);

    /// <summary>The type a Settings section's view must be.</summary>
    internal static Type SectionViewType { get; } = typeof(FrameworkElement);

    /// <summary>A navigation entry's view: a page that is not placed anywhere yet.</summary>
    internal static bool IsDisplayableNavigationView(object view) =>
        NavigationViewType.IsInstanceOfType(view) && ((FrameworkElement)view).Parent is null;

    /// <summary>A Settings section's view: an element that is not placed anywhere yet.</summary>
    internal static bool IsDisplayableSectionView(object view) =>
        SectionViewType.IsInstanceOfType(view) && ((FrameworkElement)view).Parent is null;

    /// <summary>
    /// Parses icon data exactly as the sidebar's icon does (<c>SaIcon</c>), so data that would fail there throws here,
    /// inside the host's isolation. UI thread only.
    /// </summary>
    internal static void ValidateIconPathData(string data) => _ = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), data);

    /// <summary>The contributed navigation entries, realized on first use (UI thread).</summary>
    public IReadOnlyList<RealizedShellContribution> NavigationEntries =>
        _navigationEntries ?? RealizeOnce(
            ref _navigationEntries, _contributions.NavigationEntries, BuiltInNavigationIds, "navigation entry", _canShowNavigationView);

    /// <summary>The contributed Settings sections, realized on first use (UI thread).</summary>
    public IReadOnlyList<RealizedShellContribution> SettingsSections =>
        _settingsSections ?? RealizeOnce(
            ref _settingsSections, _contributions.SettingsSections, BuiltInSettingsSectionIds, "Settings section", _canShowSectionView);

    /// <summary>
    /// The composition-supplied unlisted pages, realized on first use (UI thread): reached by id, never in the sidebar.
    /// An id that a navigation entry (realized or not) or a built-in destination has is left out.
    /// </summary>
    public IReadOnlyList<RealizedShellContribution> UnlistedPages =>
        _unlistedPages ?? RealizeOnce(
            ref _unlistedPages,
            _contributions.UnlistedPages,
            [.. BuiltInNavigationIds, .. _contributions.NavigationEntries.Select(entry => entry.Id)],
            "unlisted page",
            _canShowNavigationView);

    /// <summary>
    /// The composition-supplied links the shell draws, realized on first use (UI thread), in display order: arranged
    /// like contributions (built-in ids reserved), kept only when the target is a page realized here, and at most one
    /// at the foot of the navigation.
    /// </summary>
    public IReadOnlyList<RealizedShellLink> Links => _links ??= RealizeLinks();

    /// <summary>The one link at the foot of the navigation, or null.</summary>
    public RealizedShellLink? FooterLink => Links.FirstOrDefault(link => link.Placement == ShellLinkPlacement.SidebarFooter);

    /// <summary>The links shown as cards on the Settings page, in display order.</summary>
    public IReadOnlyList<RealizedShellLink> SettingsCards => [.. Links.Where(link => link.Placement == ShellLinkPlacement.SettingsCard)];

    /// <summary>True when <paramref name="id"/> is an unlisted page the shell shows.</summary>
    public bool IsUnlistedPage(string? id) =>
        id is not null && UnlistedPages.Any(page => string.Equals(page.Id, id, StringComparison.Ordinal));

    /// <summary>
    /// Raised by <see cref="RefreshLinkText"/>: the controls that draw links read <see cref="LabelOf"/> and
    /// <see cref="HintOf"/> again. UI thread.
    /// </summary>
    public event EventHandler? LinkTextChanged;

    /// <summary>
    /// Asks the controls that draw links to read their label and hint again (after a navigation, when the window
    /// becomes active, after a theme change). Nothing happens while no link is shown; it never realizes anything.
    /// </summary>
    public void RefreshLinkText()
    {
        if (_links is { Count: > 0 })
        {
            LinkTextChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// The link's current label: the provider's, or when it has none, returns nothing or throws (logged once, id and
    /// exception type only), the title from the resource key, else the neutral label. Never the raw id.
    /// </summary>
    public string LabelOf(RealizedShellLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return ReadLinkText(link, link.Label, "label") ?? link.Title;
    }

    /// <summary>The link's current secondary text, or null (none, nothing returned, or a provider that throws).</summary>
    public string? HintOf(RealizedShellLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return ReadLinkText(link, link.Hint, "hint");
    }

    /// <summary>Every navigation id in display order: the built-in ones, the contributed ones before the last built-in.</summary>
    public IReadOnlyList<string> NavigationIds =>
    [
        .. BuiltInNavigationIds.Where(id => id != LastNavigationId),
        .. NavigationEntries.Select(entry => entry.Id),
        LastNavigationId,
    ];

    /// <summary>Every Settings section id in display order: the built-in ones, then the contributed ones.</summary>
    public IReadOnlyList<string> SettingsSectionIds =>
        [.. BuiltInSettingsSectionIds, .. SettingsSections.Select(section => section.Id)];

    /// <summary>
    /// Places one realized view in the shell by running <paramref name="attach"/> (for example, adding it to a panel).
    /// If placing it throws, the contribution is left out and logged (exception type only) and false is returned; the
    /// caller carries on with the next one.
    /// </summary>
    public bool TryAttach(RealizedShellContribution contribution, Action<object> attach)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        ArgumentNullException.ThrowIfNull(attach);
        try
        {
            attach(contribution.View);
            return true;
        }
        catch (Exception exception)
        {
            _logger.LogError(
                "A contribution could not be placed in the shell and was left out. Id: {Id}. Exception type: {ExceptionType}.",
                contribution.Id, exception.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// M16.1: the contributed sections of the detail page of <paramref name="serverId"/>, in display order, with views
    /// created now (UI thread) for this page only; no view is cached, so every visit asks the factories again. A factory
    /// that throws or returns no view the shell can show (like a Settings section's) leaves out that section and is
    /// logged with the id and exception type only. With no contributions the list is empty and no factory runs. The
    /// order is arranged once, on the first visit, so a rejected section (a reserved or repeated id) is logged once, not
    /// on every visit; the contributions are fixed at composition, so the arrangement cannot change afterwards.
    /// </summary>
    public IReadOnlyList<RealizedShellContribution> CreateServerDetailSections(Guid serverId)
    {
        if (_contributions.ServerDetailSections.Count == 0)
        {
            return [];
        }

        var arranged = _arrangedServerDetailSections ??= ArrangeServerDetailSections();
        var realized = new List<RealizedShellContribution>(arranged.Count);
        foreach (var section in arranged)
        {
            try
            {
                var view = section.CreateView(serverId);
                if (view is null || !_canShowSectionView(view))
                {
                    _logger.LogError(
                        "A contributed server detail section was removed: its factory returned no view the shell can show (a new one, with no parent, of the required type). Id: {Id}.",
                        section.Id);
                    continue;
                }

                realized.Add(new RealizedShellContribution(
                    section.Id, TitleOf(section.Id, section.TitleResourceKey, "server detail section"), view));
            }
            catch (Exception exception)
            {
                // Never fatal: the page is built without this section.
                _logger.LogError(
                    "A contributed server detail section was removed: its factory failed. Id: {Id}. Exception type: {ExceptionType}.",
                    section.Id, exception.GetType().Name);
            }
        }

        return realized;
    }

    private IReadOnlyList<ServerDetailSection> ArrangeServerDetailSections()
    {
        var arranged = ShellContributionOrdering.Arrange(
            _contributions.ServerDetailSections, BuiltInServerDetailSectionIds, out var rejected);
        foreach (var rejection in rejected)
        {
            _logger.LogWarning(
                "A contributed server detail section was left out: {Reason}. Id: {Id}.", rejection.Reason, rejection.Section.Id);
        }

        return arranged;
    }

    /// <summary>
    /// The rows of the contributed server pages, in display order, arranged once (UI thread, the first time a detail page
    /// asks): the same rule as every kind (first id wins, then order and id), with the built-in navigation ids and the
    /// detail page's built-in cards reserved. Titles and icons are read here, inside the host's isolation; no factory runs.
    /// With no server pages the list is empty and the detail page is unchanged.
    /// </summary>
    public IReadOnlyList<ServerPageEntry> ServerPageEntries => _serverPageEntries ??= RealizeServerPageEntries();

    /// <summary>True when <paramref name="id"/> is a server page the shell shows a row for.</summary>
    public bool IsServerPage(string? id) =>
        id is not null && ServerPageEntries.Any(entry => string.Equals(entry.Id, id, StringComparison.Ordinal));

    /// <summary>
    /// Creates the view of server page <paramref name="id"/> for <paramref name="serverId"/>, now (UI thread), for this
    /// visit only; nothing is cached. False for an id that has no row, and for a factory that throws or returns no view
    /// the shell can show (like a server detail section's), which is logged with the id and exception type only.
    /// </summary>
    public bool TryCreateServerPage(string id, Guid serverId, out ServerPageEntry entry, out object view)
    {
        entry = ServerPageEntries.FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal))!;
        view = null!;
        if (entry is null)
        {
            return false;
        }

        var page = _arrangedServerPages!.First(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal));
        try
        {
            var created = page.CreateView(serverId);
            if (created is null || !_canShowSectionView(created))
            {
                _logger.LogError(
                    "A contributed server page was not opened: its factory returned no view the shell can show (a new one, with no parent, of the required type). Id: {Id}.",
                    id);
                return false;
            }

            view = created;
            return true;
        }
        catch (Exception exception)
        {
            // Never fatal: the user stays where they were.
            _logger.LogError(
                "A contributed server page was not opened: its factory failed. Id: {Id}. Exception type: {ExceptionType}.",
                id, exception.GetType().Name);
            return false;
        }
    }

    private IReadOnlyList<ServerPageEntry> RealizeServerPageEntries()
    {
        if (_contributions.ServerPages.Count == 0)
        {
            _arrangedServerPages = [];
            return [];
        }

        _arrangedServerPages = ShellContributionOrdering.Arrange(
            _contributions.ServerPages, [.. BuiltInNavigationIds, .. BuiltInServerDetailSectionIds], out var rejected);
        foreach (var rejection in rejected)
        {
            _logger.LogWarning("A contributed server page was left out: {Reason}. Id: {Id}.", rejection.Reason, rejection.Page.Id);
        }

        return
        [
            .. _arrangedServerPages.Select(page => new ServerPageEntry(
                page.Id,
                TitleOf(page.Id, page.TitleResourceKey, "server page"),
                page.DetailResourceKey is { } detail ? Lookup(detail) : null,
                IconOf(page.Id, page.IconPathData, "server page"),
                Enum.IsDefined(page.Heading) ? page.Heading : ServerPageHeading.Title,
                Enum.IsDefined(page.SidebarEntry) ? page.SidebarEntry : ServerPageSidebarEntry.Servers)),
        ];
    }

    /// <summary>
    /// The view of the contributed navigation entry or unlisted page <paramref name="id"/>; false for any other id.
    /// </summary>
    public bool TryGetNavigationView(string id, out object view)
    {
        var entry = NavigationEntries.FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal))
            ?? UnlistedPages.FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal));
        view = entry?.View!;
        return entry is not null;
    }

    private IReadOnlyList<RealizedShellLink> RealizeLinks()
    {
        if (_contributions.Links.Count == 0)
        {
            return [];
        }

        var arranged = ShellContributionOrdering.Arrange(
            _contributions.Links, [.. BuiltInNavigationIds, .. BuiltInSettingsSectionIds], out var rejected);
        foreach (var rejection in rejected)
        {
            _logger.LogWarning("A link was left out: {Reason}. Id: {Id}.", rejection.Reason, rejection.Link.Id);
        }

        var kept = new List<RealizedShellLink>(arranged.Count);
        var footer = false;
        foreach (var link in arranged)
        {
            if (!TryGetNavigationView(link.TargetId, out _))
            {
                _logger.LogWarning("A link was left out: its target is not a page the shell shows. Id: {Id}. Target: {Target}.", link.Id, link.TargetId);
                continue;
            }

            if (link.Placement == ShellLinkPlacement.SidebarFooter)
            {
                if (footer)
                {
                    _logger.LogWarning("A link was left out: the foot of the navigation holds one link and an earlier one has it. Id: {Id}.", link.Id);
                    continue;
                }

                footer = true;
            }

            kept.Add(new RealizedShellLink(
                link,
                TitleOf(link.Id, link.TitleResourceKey, "link"),
                IconOf(link.Id, link.IconPathData, "link")));
        }

        return kept;
    }

    private string? ReadLinkText(RealizedShellLink link, Func<string>? provider, string what)
    {
        if (provider is null)
        {
            return null;
        }

        try
        {
            var text = provider();
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception exception)
        {
            if (_failedLinkText.Add(link.Id + "|" + what))
            {
                _logger.LogWarning(
                    "A link's {What} provider failed; the fallback is shown. Id: {Id}. Exception type: {ExceptionType}.",
                    what, link.Id, exception.GetType().Name);
            }

            return null;
        }
    }

    private IReadOnlyList<RealizedShellContribution> RealizeOnce(
        ref IReadOnlyList<RealizedShellContribution>? cache,
        IReadOnlyList<ShellContribution> inCompositionOrder,
        IReadOnlyList<string> builtInIds,
        string kind,
        Func<object, bool> canShow)
    {
        if (_realizing)
        {
            // A factory that asks for the shell's contributions while they are being created would otherwise recurse
            // until the stack overflows, which nothing can catch. It sees none; nothing is cached, so the real read that
            // follows still realizes everything.
            _logger.LogWarning("A contribution factory read the shell's contributions while they were being created; it saw none.");
            return [];
        }

        _realizing = true;
        try
        {
            return cache = Realize(inCompositionOrder, builtInIds, kind, canShow);
        }
        finally
        {
            _realizing = false;
        }
    }

    private IReadOnlyList<RealizedShellContribution> Realize(
        IReadOnlyList<ShellContribution> inCompositionOrder,
        IReadOnlyList<string> builtInIds,
        string kind,
        Func<object, bool> canShow)
    {
        var arranged = ShellContributionOrdering.Arrange(inCompositionOrder, builtInIds, out var rejected);
        foreach (var rejection in rejected)
        {
            _logger.LogWarning(
                "A contributed {Kind} was left out: {Reason}. Id: {Id}.", kind, rejection.Reason, rejection.Contribution.Id);
        }

        var realized = new List<RealizedShellContribution>(arranged.Count);
        foreach (var contribution in arranged)
        {
            try
            {
                var view = contribution.CreateView();
                if (view is null || !canShow(view))
                {
                    _logger.LogError(
                        "A contributed {Kind} was removed: its factory returned no view the shell can show (a new one, with no parent, of the required type). Id: {Id}.",
                        kind, contribution.Id);
                    continue;
                }

                realized.Add(new RealizedShellContribution(
                    contribution.Id,
                    TitleOf(contribution.Id, contribution.TitleResourceKey, kind),
                    view,
                    IconOf(contribution.Id, contribution.IconPathData, kind)));
            }
            catch (Exception exception)
            {
                // Never fatal: one contribution that cannot be built is left out, the shell stays as it is.
                _logger.LogError(
                    "A contributed {Kind} was removed: its factory failed. Id: {Id}. Exception type: {ExceptionType}.",
                    kind, contribution.Id, exception.GetType().Name);
            }
        }

        return realized;
    }

    /// <summary>
    /// The contribution's title. A missing resource (blank, the key itself, or a lookup that throws) is logged with the
    /// id and the key and shows a neutral label, never the raw id, so the Narrator does not read an identifier. It is
    /// logged once per kind and id: a server detail section asks for its title on every visit.
    /// </summary>
    private string TitleOf(string id, string titleResourceKey, string kind)
    {
        if (Lookup(titleResourceKey) is { } title)
        {
            return title;
        }

        if (_untitled.Add(kind + "|" + id))
        {
            _logger.LogWarning(
                "A contributed {Kind} has no title resource; a neutral label is shown. Id: {Id}. Key: {Key}.",
                kind, id, titleResourceKey);
        }

        return Lookup(UntitledResourceKey) ?? UntitledFallback;
    }

    /// <summary>
    /// The contribution's icon data, parsed here: data that cannot be parsed is logged (id and exception type only) and
    /// replaced by the generic icon (null). The contribution itself stays.
    /// </summary>
    private string? IconOf(string id, string? iconPathData, string kind)
    {
        if (iconPathData is not { } data)
        {
            return null;
        }

        try
        {
            _validateIcon(data);
            return data;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                "A contributed {Kind} has icon data that cannot be parsed; the generic icon is shown. Id: {Id}. Exception type: {ExceptionType}.",
                kind, id, exception.GetType().Name);
            return null;
        }
    }

    private string? Lookup(string key)
    {
        try
        {
            var value = _title(key);
            return string.IsNullOrWhiteSpace(value) || string.Equals(value, key, StringComparison.Ordinal) ? null : value;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
