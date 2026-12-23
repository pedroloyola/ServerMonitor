using Microsoft.UI.Dispatching;
using Windows.UI.ViewManagement;

namespace ServerMonitor.App.Services;

/// <summary>
/// SVA-21. The app's ONE subscription to the Windows text size (Settings › Accessibility › Text size), feeding the shared
/// <see cref="TextScaleSource"/>. Created on first use, which must be on the UI thread (a trigger or a page reading it);
/// the UISettings instance is kept here for the life of the process so its event stays subscribed. Nothing else in the
/// app subscribes to TextScaleFactorChanged (an architecture test checks it).
/// </summary>
public static class SystemTextScale
{
    private static UISettings? _settings;
    private static TextScaleSource? _shared;

    /// <summary>The shared source. First access on the UI thread.</summary>
    public static TextScaleSource Shared => _shared ??= Create();

    private static TextScaleSource Create()
    {
        var queue = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("The shared text scale is first read on the UI thread.");
        _settings = new UISettings();
        var source = new TextScaleSource(_settings.TextScaleFactor, action => queue.TryEnqueue(() => action()));
        // Raised off the UI thread: the source applies it through the queue.
        _settings.TextScaleFactorChanged += (sender, _) => source.OnSystemChanged(sender.TextScaleFactor);
        return source;
    }
}
