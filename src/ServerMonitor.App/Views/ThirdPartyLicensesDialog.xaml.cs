using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using ServerMonitor.App.Services;
using Windows.UI.ViewManagement;

namespace ServerMonitor.App.Views;

/// <summary>
/// SVA-40: shows the packaged third-party notices. The file is read and parsed off the UI thread when the dialog opens;
/// every block becomes plain, selectable text (an entry: its name in Medium, the copyright and licence below it). A
/// file with an unexpected shape is shown as its raw text; a missing or unreadable one as one short localized line.
/// </summary>
public sealed partial class ThirdPartyLicensesDialog : ContentDialog
{
    private readonly ThirdPartyNoticesReader _reader;
    private readonly ILogger _logger;
    private readonly UISettings _uiSettings = new();
    private bool _isClosed;

    public ThirdPartyLicensesDialog(ThirdPartyNoticesReader reader, ILogger logger)
    {
        _reader = reader;
        _logger = logger;
        InitializeComponent();
    }

    private async void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        FitNoticesArea();
        if (XamlRoot is { } root)
        {
            root.Changed += OnXamlRootChanged;
        }

        _uiSettings.TextScaleFactorChanged += OnTextScaleFactorChanged;

        ThirdPartyNoticesDocument? document;
        try
        {
            document = await _reader.ReadAsync();
        }
        catch (Exception exception)
        {
            _logger.LogWarning("The third-party notices could not be loaded. Exception type: {ExceptionType}.", exception.GetType().Name);
            document = null;
        }

        if (_isClosed)
        {
            return;
        }

        try
        {
            Render(document);
        }
        catch (Exception exception)
        {
            _logger.LogWarning("The third-party notices could not be shown. Exception type: {ExceptionType}.", exception.GetType().Name);
            ShowUnavailable();
        }
    }

    private void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        _isClosed = true;
        _uiSettings.TextScaleFactorChanged -= OnTextScaleFactorChanged;
        if (XamlRoot is { } root)
        {
            root.Changed -= OnXamlRootChanged;
        }
    }

    private void Render(ThirdPartyNoticesDocument? document)
    {
        if (document is null)
        {
            ShowUnavailable();
            return;
        }

        RemoveNotices();
        if (document.RawText is { } raw)
        {
            NoticesPanel.Children.Add(Text(raw, "NoticeDetailTextStyle"));
            return;
        }

        foreach (var block in document.Blocks)
        {
            NoticesPanel.Children.Add(block.Kind switch
            {
                ThirdPartyNoticeBlockKind.Heading => Heading(block),
                ThirdPartyNoticeBlockKind.Entry => Entry(block),
                _ => Text(block.Text, "NoticeDetailTextStyle")
            });
        }
    }

    private void ShowUnavailable()
    {
        RemoveNotices();
        UnavailableText.Visibility = Visibility.Visible;
    }

    private void RemoveNotices()
    {
        UnavailableText.Visibility = Visibility.Collapsed;
        for (var i = NoticesPanel.Children.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(NoticesPanel.Children[i], UnavailableText))
            {
                NoticesPanel.Children.RemoveAt(i);
            }
        }
    }

    private StackPanel Entry(ThirdPartyNoticeBlock block)
    {
        // 368:827: name and detail 3 apart; read by their texts, the group itself carries no second name.
        var entry = new StackPanel { Spacing = 3 };
        entry.Children.Add(Text(block.Text, "NoticeNameTextStyle"));
        if (block.Detail.Length > 0)
        {
            entry.Children.Add(Text(block.Detail, "NoticeDetailTextStyle"));
        }

        return entry;
    }

    private TextBlock Heading(ThirdPartyNoticeBlock block)
    {
        // The dialog title is the Level1 heading; the file's own headings sit under it.
        var heading = Text(block.Text, "NoticeNameTextStyle");
        AutomationProperties.SetHeadingLevel(heading, block.Level <= 1 ? AutomationHeadingLevel.Level2 : AutomationHeadingLevel.Level3);
        return heading;
    }

    private TextBlock Text(string text, string styleKey) =>
        new() { Text = text, Style = (Style)Resources[styleKey] };

    private void FitNoticesArea()
    {
        if (XamlRoot is { } root)
        {
            NoticesSurface.Height = ThirdPartyLicensesLayout.NoticesAreaHeight(root.Size.Height, _uiSettings.TextScaleFactor);
        }
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => FitNoticesArea();

    // Raised off the UI thread.
    private void OnTextScaleFactorChanged(UISettings sender, object args) =>
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!_isClosed)
            {
                FitNoticesArea();
            }
        });
}
