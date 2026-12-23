using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using ServerMonitor.App.Controls.Primitives;
using ServerMonitor.App.Services;
using ServerMonitor.App.ViewModels;

namespace ServerMonitor.App.Views;

/// <summary>
/// "Definições", the General Settings sub-page (UI.5 §4; "Dados e servidores" is <see cref="SettingsDataPage"/>).
/// A singleton: code-behind is view logic only (bringing the Background section into view).
/// </summary>
public sealed partial class SettingsPage : Page, ISettingsNavigationTarget, ITextScaleListener
{
    private readonly List<(RealizedShellLink Link, Button Card, SettingsLinkCardContent Content)> _linkCards = [];
    private ColumnDefinition? _cardColumn;
    private readonly ShellContributionHost _contributions;
    private readonly INavigationService _navigation;
    private bool _themeItemsPending;

    public SettingsPage(
        SettingsViewModel viewModel,
        WindowModeViewModel windowMode,
        ShellContributionHost contributions,
        INavigationService navigation)
    {
        InitializeComponent();
        ViewModel = viewModel;
        WindowMode = windowMode;
        DataContext = ViewModel;
        _contributions = contributions;
        _navigation = navigation;
        AddContributedSections(contributions);
        AddLinkCards(contributions);
        // FIX-OVERVIEW-FIT D-3: the cards follow the viewport and the widest card text (a text, language or text-scale
        // change resizes a text block).
        WidthStates.CurrentStateChanged += (_, _) => PlaceLinkCards();
        Loaded += (_, _) => PlaceLinkCards();
        // LOW-1: the columns come from the page's own ActualWidth, so its resize is the direct trigger; the text hooks
        // below add text, language and text-scale changes.
        SizeChanged += (_, _) => PlaceLinkCards();
        DataDisclosureText.SizeChanged += (_, _) => PlaceLinkCards();
        AboutDisclosureText.SizeChanged += (_, _) => PlaceLinkCards();
        // SVA-21: a text-scale change while the page is open crosses the scaled 700 through WidthStates (the trigger
        // listens to the shared source), and resizes the card texts above; both re-place the cards. The page is also
        // told the change itself (OnTextScaleChanged), so the cards are placed once more after the new scale is the
        // shared one and the state has moved, whatever order the text resize and the trigger came in.
        Loaded += (_, _) =>
        {
            SystemTextScale.Shared.Subscribe(this);
            SizeThemeItems();
        };
        Unloaded += (_, _) => SystemTextScale.Shared.Unsubscribe(this);
        // A drag that held the theme track when the scale changed: the items are sized once it lets go.
        ThemeTrack.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, _) => SizeThemeItemsIfPending()), handledEventsToo: true);
        ThemeTrack.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => SizeThemeItemsIfPending()), handledEventsToo: true);
        Loaded += OnLoaded;
    }

    /// <summary>
    /// M15.4a r4 (Figma): the composition-supplied Settings cards, between "Dados e servidores" and "Sobre o ServerAlyzer",
    /// drawn by <c>SettingsLinkCardTemplate</c> (glass disclosure, icon, label, the hint visible after it, arrow); the
    /// label is the Narrator's name and the hint the help text. A click opens the card's page through the navigation (its
    /// exit guard included). With none, nothing here touches the grid.
    /// </summary>
    private void AddLinkCards(ShellContributionHost contributions)
    {
        var template = (DataTemplate)Resources["SettingsLinkCardTemplate"];
        foreach (var link in contributions.SettingsCards)
        {
            var content = new SettingsLinkCardContent(link.IconPathData ?? (string)Application.Current.Resources["SaIconPackageData"]);
            var card = new Button
            {
                Style = (Style)Application.Current.Resources["SaDisclosureButtonStyle"],
                Content = content,
                ContentTemplate = template,
            };
            var target = link.TargetId;
            card.Click += (_, _) => _navigation.GoToContribution(target);
            // D-3: its template text is realised with the card; a resize re-checks the widest text.
            card.SizeChanged += (_, _) => PlaceLinkCards();
            // D-4: before "Sobre", so the tree order is the visual order (Tab and Narrator alike).
            SettingsLinkCardLayout.AddBefore(DisclosureGrid.Children, AboutDisclosure, card);
            _linkCards.Add((link, card, content));
        }

        if (_linkCards.Count == 0) return;
        // The third column of the wide row (zero below 700, where the XAML zeroes the second).
        _cardColumn = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        DisclosureGrid.ColumnDefinitions.Add(_cardColumn);
        ApplyLinkCardText();
        Loaded += (_, _) =>
        {
            ApplyLinkCardText();
            _contributions.LinkTextChanged += OnLinkTextChanged;
        };
        Unloaded += (_, _) => _contributions.LinkTextChanged -= OnLinkTextChanged;
    }

    /// <summary>
    /// M15.4a r4 + FIX-OVERVIEW-FIT D-3: every card's cell (SettingsLinkCardLayout) for the viewport and the widest card
    /// text: "Sobre" always, the columns and gaps (one per row: the Narrow state's arrangement, also at 700 and above when
    /// a text would not fit), then the contributed cards, the third column and the rows when there are any. Without a
    /// contributed card and with the texts fitting, this is the XAML's row exactly: "Sobre" at (0,1) wide, (1,0) narrow.
    /// </summary>
    private void PlaceLinkCards()
    {
        var count = _linkCards.Count;
        var columns = SettingsLinkCardLayout.Columns(count, ActualWidth, WidestCardText(), SystemTextScale.Shared.Scale);
        var stacked = columns == 1;
        var (aboutRow, aboutColumn) = SettingsLinkCardLayout.Place(SettingsLinkCardLayout.AboutSequence(count), columns);
        Grid.SetRow(AboutDisclosure, aboutRow);
        Grid.SetColumn(AboutDisclosure, aboutColumn);
        DisclosureColumn2.Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        DisclosureGrid.ColumnSpacing = stacked ? 0 : (double)Application.Current.Resources["SaSpace24"];
        // One per row, or a wide second row of cards: the narrow row gap; a single wide row: none (the XAML's).
        DisclosureGrid.RowSpacing = stacked || SettingsLinkCardLayout.UsedRows(count, columns) > 1
            ? (double)Application.Current.Resources["SaSpace12"]
            : 0;
        if (count == 0) return;

        _cardColumn!.Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        var rows = SettingsLinkCardLayout.Rows(count, columns);
        while (DisclosureGrid.RowDefinitions.Count < rows) DisclosureGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        while (DisclosureGrid.RowDefinitions.Count > rows) DisclosureGrid.RowDefinitions.RemoveAt(DisclosureGrid.RowDefinitions.Count - 1);
        for (var i = 0; i < count; i++)
        {
            var (row, column) = SettingsLinkCardLayout.Place(SettingsLinkCardLayout.ContributedSequence(i), columns);
            Grid.SetRow(_linkCards[i].Card, row);
            Grid.SetColumn(_linkCards[i].Card, column);
        }
    }

    /// <summary>
    /// SVA-21 PR A: told by the shared source on the UI thread, after <see cref="TextScaleSource.Scale"/> holds the new
    /// value. The work runs on the next dispatcher turn at Low priority: after every listener (the WidthStates triggers
    /// included) was told, the state has moved and the texts were re-measured at the new scale.
    /// </summary>
    void ITextScaleListener.OnTextScaleChanged(double scale) =>
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, OnTextScaleApplied);

    private void OnTextScaleApplied()
    {
        SizeThemeItems();
        PlaceLinkCards();
    }

    /// <summary>
    /// SVA-21 PR A: the three theme items get one fixed width for the current text scale (SettingsThemeItemLayout): the
    /// widest label measured in Medium. Run on load and on a scale change only, never from a size change, so a label
    /// turning Medium under a drag never moves the items. While the track (the panel the drag captures on) holds the
    /// pointer, it waits for the release.
    /// </summary>
    private void SizeThemeItems()
    {
        if (ThemeTrack.PointerCaptures is { Count: > 0 })
        {
            _themeItemsPending = true;
            return;
        }

        _themeItemsPending = false;
        var widest = 0d;
        foreach (var label in (TextBlock[])[ThemeSystemLabel, ThemeLightLabel, ThemeDarkLabel])
        {
            widest = Math.Max(widest, MediumWidth(label));
        }

        var width = SettingsThemeItemLayout.Width(widest);
        foreach (var item in (RadioButton[])[ThemeSystemItem, ThemeLightItem, ThemeDarkItem])
        {
            if (item.Width != width) item.Width = width;
        }
    }

    private void SizeThemeItemsIfPending()
    {
        if (_themeItemsPending) DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, SizeThemeItems);
    }

    /// <summary>The one-line width of a theme label in Medium (the checked weight), its own weight restored after.</summary>
    private static double MediumWidth(TextBlock label)
    {
        var local = label.ReadLocalValue(TextBlock.FontWeightProperty);
        label.FontWeight = Microsoft.UI.Text.FontWeights.Medium;
        try
        {
            label.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            return label.DesiredSize.Width;
        }
        finally
        {
            if (local == DependencyProperty.UnsetValue) label.ClearValue(TextBlock.FontWeightProperty);
            else label.SetValue(TextBlock.FontWeightProperty, local);
            label.InvalidateMeasure();
        }
    }

    /// <summary>
    /// D-3: the widest one-line width any card's text needs: the two built-in cards and each contributed card's
    /// template text (label + hint), each measured unconstrained.
    /// </summary>
    private double WidestCardText()
    {
        var widest = Math.Max(UnconstrainedWidth(DataDisclosureText), UnconstrainedWidth(AboutDisclosureText));
        foreach (var (_, card, _) in _linkCards)
        {
            if (card.ContentTemplateRoot is Panel root && root.Children.OfType<TextBlock>().FirstOrDefault() is { } text)
            {
                widest = Math.Max(widest, UnconstrainedWidth(text));
            }
        }

        return widest;
    }

    /// <summary>The width <paramref name="text"/> needs on one line; its layout is then measured again in its column.</summary>
    private static double UnconstrainedWidth(TextBlock text)
    {
        text.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = text.DesiredSize.Width;
        text.InvalidateMeasure();
        return width;
    }

    private void OnLinkTextChanged(object? sender, EventArgs args) => ApplyLinkCardText();

    /// <summary>M15.4a: each card's label and hint, read again through the shell (its try/catch, its fallbacks).</summary>
    private void ApplyLinkCardText()
    {
        foreach (var (link, card, content) in _linkCards)
        {
            var text = _contributions.LabelOf(link);
            var hint = _contributions.HintOf(link);
            content.SetText(text, hint);
            AutomationProperties.SetName(card, text);
            AutomationProperties.SetHelpText(card, hint ?? string.Empty);
        }

        // D-3: a new label or hint can change the widest text, and so the columns.
        PlaceLinkCards();
    }

    /// <summary>
    /// M15.4a: each contributed section as a titled block like the built-in ones (heading level 2, then the view). The
    /// views are created here, on the UI thread, once (the page is a singleton); a factory that failed was already left
    /// out by the host. Each section is placed through the host's <see cref="ShellContributionHost.TryAttach"/>, so a
    /// view that still fails when it is added leaves out that section only and this page still builds. With none the
    /// host stays collapsed.
    /// </summary>
    private void AddContributedSections(ShellContributionHost contributions)
    {
        foreach (var section in contributions.SettingsSections)
        {
            contributions.TryAttach(section, view =>
            {
                var title = new TextBlock { Text = section.Title, Style = (Microsoft.UI.Xaml.Style)Microsoft.UI.Xaml.Application.Current.Resources["SaCardTitleTextStyle"] };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
                var block = new StackPanel { Spacing = 10 };
                block.Children.Add(title);
                block.Children.Add((Microsoft.UI.Xaml.UIElement)view);
                ContributedSections.Children.Add(block); // last: a block that failed above never reaches the page
            });
        }

        ContributedSections.Visibility = ContributedSections.Children.Count > 0
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;
    }

    public SettingsViewModel ViewModel { get; }

    /// <summary>Backs the compact widget's always-on-top preference toggle.</summary>
    public WindowModeViewModel WindowMode { get; }

    /// <summary>
    /// Cortex #6: a Background request made while this page is ALREADY shown (tray loss / degradation toast with
    /// Settings open) gets no Loaded — the navigation calls this instead, so it is honoured now, not on the next visit.
    /// </summary>
    public void OnNavigatedToAgain() => BringRequestedSectionIntoView();

    /// <summary>Cortex B1 M-1: Loaded has run (the request can be honoured now); before that, Loaded consumes it.</summary>
    public bool IsReadyForSectionRequest => IsLoaded;

    private async void OnLoaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        // Consume any pending "land on the Background section" request FIRST (M13 S2 §11): it is set by
        // the background notice's activation around the navigation, and it is what makes that activation
        // open on the right section instead of the top of Settings.
        BringRequestedSectionIntoView();
        await ViewModel.LoadAsync();
    }

    private void BringRequestedSectionIntoView()
    {
        ViewModel.NotifyNavigatedTo();
        if (ViewModel.IsBackgroundSectionRequested)
        {
            // M13 S2 §11 / Beacon C1 M4 (same pattern as About): in view AND focused on its toggle, after the layout pass.
            BackgroundSection.StartBringIntoView();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                BackgroundControl.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
                BackgroundSection.StartBringIntoView();
            });
        }
        else
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => ShellPageFocus.FocusHeading(this));
        }
    }
}
