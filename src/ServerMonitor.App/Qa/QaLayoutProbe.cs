using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using ServerMonitor.App.Controls;
using ServerMonitor.App.Controls.Primitives;
using ServerMonitor.App.Services;
using ServerMonitor.App.ViewModels;
using ServerMonitor.App.Views;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI.ViewManagement;

namespace ServerMonitor.App.Qa;

/// <summary>
/// QA-ONLY (SVA-21 PR 0, SVA-73). The WinUI half of <c>--qa-layout-probe</c>: it walks the screens of the harness the app
/// was started with, resizes the window to each of its widths on every screen (SVA-83: Standard from the app's minimum),
/// measures every visible TextBlock, writes <see cref="QaLayoutProbePolicy.ReportFileName"/> into the launch's per-process
/// QA folder and exits (0 with a report, 3 on a harness error). SVA-83: Narrow is measured only on a screen where it reaches
/// another state than the minimum (the rest are listed as skipped), and the step under way is kept in
/// <see cref="QaLayoutProbeStage.FileName"/> next to the report. It reads the layout only: no setting, no file outside the
/// QA folder, no network.
/// The report carries element paths and sizes, never text content. Excluded from Release (see ServerMonitor.App.csproj).
/// </summary>
internal static class QaLayoutProbe
{
    public const int HarnessErrorExitCode = 3;

    // Window widths in DIPs: Narrow puts a page's content under its first breakpoint, Wide well above it; SVA-83: Standard
    // starts at the smallest window the app allows (QaLayoutProbeAnalysis.StandardWidths, measured for this window's frame),
    // and Narrow is skipped where it reaches the minimum's state (QaLayoutProbeAnalysis.SkipsNarrow).
    // Compact has its own two limits. The report records the VisualState each width reached, so a wrong guess shows
    // instead of passing silently.
    private static readonly (string Name, int Dips)[] CompactWidths = [("narrow", 320), ("wide", 432)];
    private const int StandardHeightDips = 900;
    private const int CompactHeightDips = 704;

    // A screen is measured once three readings in a row agree, so late data or an entrance never leaves half a page measured.
    // SVA-73: shorter waits than PR 0 (100 ms instead of 300 + 300, then 150 per round), one more agreeing reading instead.
    private const int MaxSettleRounds = 30;
    private const int SettleDelayMs = 100;
    private const int PollDelayMs = 50;

    // SVA-73: the screen and width being measured, for the crash record. Written on the UI thread; a crash on another thread
    // reads its last value. SVA-83: the same stage also goes to QaLayoutProbeStage.FileName on every step (SetStage).
    private static string? s_stage;

    // SVA-83: the launch's QA folder for the stage file, once it is known to be safe to write; null writes nothing.
    private static string? s_stageDirectory;

    // SVA-73: the DIPs the content adds to the client area (the caption band), learned on the first capture. UI thread only.
    private static double s_captionBand;

    // An items repeater parks the elements it recycles far outside the window: not on screen, not a finding.
    private const double ParkedAt = -5000;

    /// <summary>
    /// One screen of a tour: how to get there and the element that holds it. The name is ours, never a text. A screen that
    /// turns into an icon rail (the sidebar) is captured empty below <see cref="ShellLayout.RailBreakpoint"/> of the width
    /// really measured, and only there: at a wider window no text is still an error.
    /// </summary>
    private sealed record ProbeScreen(string Name, Func<DependencyObject, bool> IsRoot, Func<Task>? Open = null, bool IconRailWhenNarrow = false);

    public static bool IsRequested() => QaLayoutProbePolicy.IsRequested(Environment.GetCommandLineArgs(), isDebugBuild: true);

    public static async Task RunAndExitAsync(MainWindow window, INavigationService navigation, DashboardViewModel dashboard)
    {
        var language = QaUiLanguageComposition.RequestedLanguage() ?? "default";
        var captures = new List<QaLayoutCapture>();
        var skipped = new List<QaLayoutSkip>();
        var errors = new List<string>();
        double scale = 0;
        var widthsPerScreen = 0;
        RecordCrashes();
        OpenStageFile();
        SetStage(null, null, 0, "start");
        try
        {
            scale = new UISettings().TextScaleFactor;
            var tour = QaLayoutProbePolicy.Tour(Environment.GetCommandLineArgs()) ?? throw new InvalidOperationException("No tour for this launch.");
            var compact = tour == QaLayoutProbeTour.Compact;
            var widths = compact ? CompactWidths : StandardWidths(window);
            widthsPerScreen = widths.Count;
            var height = compact ? CompactHeightDips : StandardHeightDips;
            foreach (var screen in Screens(tour, window, navigation, dashboard))
            {
                // One screen that fails is reported by name; the others are still measured.
                try
                {
                    SetStage(screen.Name, null, 0, "open");
                    if (screen.Open is not null) await screen.Open();
                    QaLayoutCapture? minimum = null;
                    foreach (var (name, dips) in widths)
                    {
                        // SVA-83: Narrow is measured only where it reaches another state than the minimum.
                        if (minimum is not null && await SameStateAsync(window, screen, minimum, name, dips, height) is { } skip)
                        {
                            skipped.Add(skip);
                            continue;
                        }

                        var capture = await CaptureAsync(window, screen, name, dips, height);
                        captures.Add(capture);
                        if (name == "minimum") minimum = capture;
                    }
                }
                catch (Exception exception)
                {
                    errors.Add($"{screen.Name}: {exception}");
                }
            }
        }
        catch (Exception exception)
        {
            errors.Add(exception.ToString());
        }

        SetStage(null, null, 0, "report");
        var exitCode = errors.Count == 0 ? 0 : HarnessErrorExitCode;
        try
        {
            Write(new(QaLayoutProbeReport.SchemaId, Now(), language, scale, captures, QaLayoutProbeAnalysis.Analyze(captures),
                errors.Count == 0 ? null : string.Join("\n", errors), widthsPerScreen, skipped));
        }
        catch
        {
            exitCode = HarnessErrorExitCode; // The exit code alone still reports the harness error.
        }

        // SVA-83: a launch killed after this point hung in its own exit, not in a screen.
        SetStage(null, null, 0, "exit");
        Environment.Exit(exitCode);
    }

    /// <summary>
    /// SVA-83. The stage file goes where the report goes (the launch's per-process QA folder), and only when that folder
    /// does not cross a reparse point; otherwise no stage is written and the probe goes on.
    /// </summary>
    private static void OpenStageFile()
    {
        try
        {
            var directory = QaStartupIsolation.DefaultRoot();
            if (QaPathSafety.CrossesReparsePoint(directory)) return;
            Directory.CreateDirectory(directory);
            s_stageDirectory = directory;
        }
        catch
        {
            s_stageDirectory = null;
        }
    }

    /// <summary>
    /// SVA-83. Records the step the probe starts, for the crash record and in the stage file, so a launch the script has to
    /// kill still says where it was. Best effort: a stage that cannot be written never stops the probe. UI thread only.
    /// </summary>
    private static void SetStage(string? screen, string? width, int dips, string step)
    {
        var stage = QaLayoutProbeStage.Create(screen, width, dips, step, DateTime.UtcNow);
        s_stage = stage.Label;
        if (s_stageDirectory is null) return;
        try
        {
            File.WriteAllText(Path.Combine(s_stageDirectory, QaLayoutProbeStage.FileName), JsonSerializer.Serialize(stage, QaLayoutProbeReport.JsonOptions));
        }
        catch
        {
            // The script then says the stage could not be read; the launch is still measured.
        }
    }

    /// <summary>
    /// SVA-83. The quick check for Narrow: resize, let the layout run, and read the screen's WidthStates state twice. When it
    /// is the minimum's (<see cref="QaLayoutProbeAnalysis.SkipsNarrow"/>) the width is recorded as skipped and not measured
    /// again; otherwise null, and the full capture follows. No text is read here.
    /// </summary>
    private static async Task<QaLayoutSkip?> SameStateAsync(Window window, ProbeScreen screen, QaLayoutCapture minimum, string name, int dips, int heightDips)
    {
        if (name != "narrow") return null;
        SetStage(screen.Name, name, dips, "check");
        var content = window.Content as FrameworkElement ?? throw new InvalidOperationException("The window has no content.");
        var rasterization = content.XamlRoot?.RasterizationScale ?? 1.0;
        window.AppWindow.ResizeClient(new SizeInt32(
            (int)Math.Round(dips * rasterization), (int)Math.Round((heightDips - s_captionBand) * rasterization)));
        FrameworkElement? root = null;
        await UntilAsync(
            () =>
            {
                content.UpdateLayout();
                root = Find(content, screen.IsRoot) as FrameworkElement;
                return root is { IsLoaded: true, ActualWidth: > 0 } && IsShown(root, content);
            },
            "the screen");
        await Task.Delay(SettleDelayMs);
        content.UpdateLayout();
        var state = WidthState(root!);
        await Task.Delay(SettleDelayMs);
        content.UpdateLayout();
        var again = WidthState(root!);
        return QaLayoutProbeAnalysis.SkipsNarrow(minimum, name, dips, content.ActualWidth, state, again)
            ? new QaLayoutSkip(screen.Name, name, dips, state!, minimum.Width)
            : null;
    }

    /// <summary>
    /// SVA-73. An unhandled exception (a stowed one ends the process with 0xC000027B) leaves no report, so the type, HRESULT
    /// and stack go to <see cref="QaLayoutProbeCrash.FileName"/> first. It is not marked handled: the process still dies with
    /// its own exit code, and the script lists it as a crash.
    /// </summary>
    private static void RecordCrashes()
    {
        Application.Current.UnhandledException += (_, args) => WriteCrash(args.Exception, "xaml");
        AppDomain.CurrentDomain.UnhandledException += (_, args) => WriteCrash(args.ExceptionObject as Exception, "appdomain");
    }

    private static void WriteCrash(Exception? exception, string source)
    {
        try
        {
            var directory = QaStartupIsolation.DefaultRoot();
            if (QaPathSafety.CrossesReparsePoint(directory)) return;
            Directory.CreateDirectory(directory);
            var crash = QaLayoutProbeCrash.From(exception, source, s_stage, Now());
            File.WriteAllText(Path.Combine(directory, QaLayoutProbeCrash.FileName), JsonSerializer.Serialize(crash, QaLayoutProbeReport.JsonOptions));
        }
        catch
        {
            // The exit code alone still reports the crash.
        }
    }

    private static IReadOnlyList<ProbeScreen> Screens(QaLayoutProbeTour tour, MainWindow window, INavigationService navigation, DashboardViewModel dashboard)
    {
        ProbeScreen Detail(string name, string server) => new(name, node => node is ServerDetailPage, async () =>
        {
            await UntilAsync(() => dashboard.VisibleServers.Any(card => card.Server.Name == server), "the synthetic servers");
            navigation.GoToServerDetail(dashboard.VisibleServers.First(card => card.Server.Name == server).Server.Id, ServerDetailOrigin.Servers);
        });
        ProbeScreen History(string name, string scenario) => new(name, node => node is HistoryPage, () =>
        {
            var server = QaHistoryCatalog.Scenarios.First(s => s.Label == scenario).Server;
            navigation.GoToHistory(server.Id, server.Name);
            return Task.CompletedTask;
        });
        ProbeScreen Workloads(string name, string scenario) => new(name, node => node is WorkloadsPage, () =>
        {
            var server = QaWorkloadsCatalog.Scenarios.First(s => s.Label == scenario).Server;
            navigation.GoToWorkloads(server.Id, server.Name);
            return Task.CompletedTask;
        });
        ProbeScreen Onboarding(int step) => new($"FirstRun.{step}", node => node is OnboardingView, async () =>
        {
            await UntilAsync(() => window.Onboarding.IsVisible, "the onboarding");
            while (window.Onboarding.Step < step)
            {
                // Next() does nothing once the onboarding is gone: without this the loop would never end.
                if (!window.Onboarding.IsVisible) throw new InvalidOperationException("The onboarding closed before its step.");
                window.Onboarding.Next();
            }
        });
        static Func<Task> Go(Action navigate) => () =>
        {
            navigate();
            return Task.CompletedTask;
        };

        return tour switch
        {
            QaLayoutProbeTour.Overview =>
            [
                new("Settings", node => node is SettingsPage),
                new("SettingsData", node => node is SettingsDataPage, Go(() => navigation.GoToSettings(SettingsSection.Data))),
                new("Overview", node => node is DashboardPage, Go(navigation.GoToDashboard)),
                new("Sidebar", node => node is SaSidebar, IconRailWhenNarrow: true),
                new("Servers", node => node is ServersPage, Go(navigation.GoToServers)),
                Detail("ServerDetail.healthy", "prod-web-01"),
                Detail("ServerDetail.offline", "backup-nas"),
                Detail("ServerDetail.hostkey", "hostkey-changed-01"),
                // SVA-73: the first reading (no snapshot yet, no error): the collecting card and the info strip skeleton.
                Detail("ServerDetail.collecting", "new-01"),
                // SVA-71: the "Discos" list, with the longest disk name (the overview's warning shows it too).
                Detail("ServerDetail.disks", "archive-01"),
            ],
            QaLayoutProbeTour.FirstRun => [Onboarding(1), Onboarding(2), Onboarding(3)],
            QaLayoutProbeTour.Editor => [new(EditorScreen(), node => node is ServerEditorPage)],
            QaLayoutProbeTour.History => [History("History.data", "Figma"), History("History.unavailable", "DB unavailable")],
            QaLayoutProbeTour.Workloads => [Workloads("Workloads.problems", "Figma (problems)"), Workloads("Workloads.refused", "Docker: permission denied")],
            _ => [new(CompactScreen(), node => node is FrameworkElement { Name: "CompactRoot" })],
        };
    }

    // SVA-83: the frame (outer minus client width) is measured on this window, as the app's own clamp sees it.
    private static IReadOnlyList<(string Name, int Dips)> StandardWidths(Window window) =>
        QaLayoutProbeAnalysis.StandardWidths(
            window.AppWindow.Size.Width - window.AppWindow.ClientSize.Width,
            (window.Content as FrameworkElement)?.XamlRoot?.RasterizationScale ?? 1.0);

    // SVA-73: the Figma scenario is reported as "Compact" (comparable with earlier runs), any other as "Compact.<scenario>".
    private static string CompactScreen() =>
        QaShellStartup.Value(Environment.GetCommandLineArgs(), QaCompactComposition.ScenarioFlag) is { } scenario
            && scenario != QaCompactCatalog.DefaultScenario ? "Compact." + scenario : "Compact";

    // "editor-edit:1" is reported as "Editor.edit".
    private static string EditorScreen() =>
        "Editor." + QaShellStartup.Value(Environment.GetCommandLineArgs(), QaShellStartup.StartFlag)!["editor-".Length..].Split(':')[0];

    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        for (var attempt = 0; attempt < 10_000 / PollDelayMs; attempt++)
        {
            if (condition()) return;
            await Task.Delay(PollDelayMs);
        }

        throw new TimeoutException($"Waited 10 s for {what}.");
    }

    private static async Task<QaLayoutCapture> CaptureAsync(Window window, ProbeScreen screen, string name, int dips, int heightDips)
    {
        var content = window.Content as FrameworkElement ?? throw new InvalidOperationException("The window has no content.");
        var rasterization = content.XamlRoot?.RasterizationScale ?? 1.0;
        SetStage(screen.Name, name, dips, "resize");
        // SVA-73: the client area, so the content gets the width asked for (Resize set the outer size, borders included).
        // The main window extends its content into the title bar (MainWindow.ConfigureWindow), so the content is the
        // AppWindow client area plus the caption band: size by the content, so every width and scale gets the same content
        // height. SVA-73: the band is learned on the first capture and asked for directly after that, so a capture settles
        // once instead of twice; a capture that still misses the height corrects it again.
        window.AppWindow.ResizeClient(new SizeInt32(
            (int)Math.Round(dips * rasterization), (int)Math.Round((heightDips - s_captionBand) * rasterization)));
        SetStage(screen.Name, name, dips, "settle");
        var root = await SettledAsync(content, screen);
        var (clientWidth, clientHeight) = (content.ActualWidth, content.ActualHeight);
        var extraHeight = clientHeight - heightDips;
        if (double.IsFinite(extraHeight) && Math.Abs(extraHeight) > QaLayoutProbeAnalysis.Tolerance)
        {
            s_captionBand += extraHeight;
            window.AppWindow.ResizeClient(new SizeInt32(
                (int)Math.Round(dips * rasterization), (int)Math.Round((heightDips - s_captionBand) * rasterization)));
            root = await SettledAsync(content, screen);
            (clientWidth, clientHeight) = (content.ActualWidth, content.ActualHeight);
        }

        // A window larger than the display is cut down by Windows: what would be measured is another width or a shorter
        // page, so it is an error with both sizes, never a result. The real height goes in the capture.
        if (!QaLayoutProbeAnalysis.WidthReached(dips, clientWidth) || !QaLayoutProbeAnalysis.HeightReached(heightDips, clientHeight))
        {
            throw new InvalidOperationException(FormattableString.Invariant(
                $"The window did not reach {dips}x{heightDips} DIPs ({name}): it is {Math.Round(clientWidth)}x{Math.Round(clientHeight)}."));
        }

        SetStage(screen.Name, name, dips, "measure");
        var texts = Measure(root);
        if (texts.Count == 0 && !QaLayoutProbeAnalysis.AcceptsNoText(screen.IconRailWhenNarrow, clientWidth, ShellLayout.RailBreakpoint))
        {
            throw new InvalidOperationException(FormattableString.Invariant($"The screen shows no text at {Math.Round(clientWidth)} DIPs ({name})."));
        }

        var (visibleLeft, visibleWidth) = VisibleArea(root);
        return new(name, dips, WidthState(root), texts, visibleLeft, visibleWidth, screen.Name, clientWidth, clientHeight);
    }

    private static string? WidthState(FrameworkElement root)
    {
        if (root.Name == "CompactRoot") return CompactRows(root);
        var content = root is UserControl { Content: FrameworkElement child } ? child : root;
        return VisualStateManager.GetVisualStateGroups(content).FirstOrDefault(g => g.Name == "WidthStates")?.CurrentState?.Name;
    }

    /// <summary>
    /// SVA-73: Compact has no WidthStates; its state is the first server row's height and how many rows the list shows
    /// (its viewport over the row plus the list's 8 step), e.g. "row 80, 6.6 in view".
    /// </summary>
    private static string? CompactRows(FrameworkElement root)
    {
        if (Find(root, node => node is ScrollViewer { Name: "ListScroller" }) is not ScrollViewer scroller
            || Find(scroller, node => node is ItemsRepeater { Name: "CompactRepeater" }) is not ItemsRepeater repeater)
        {
            return null;
        }

        FrameworkElement? first = null;
        var count = VisualTreeHelper.GetChildrenCount(repeater);
        for (var i = 0; i < count; i++)
        {
            if (VisualTreeHelper.GetChild(repeater, i) is not FrameworkElement row || row.ActualHeight <= 0) continue;
            var y = row.TransformToVisual(repeater).TransformPoint(new Point(0, 0)).Y;
            if (y < ParkedAt) continue;
            if (first is null || y < first.TransformToVisual(repeater).TransformPoint(new Point(0, 0)).Y) first = row;
        }

        if (first is null || scroller.ViewportHeight <= 0) return null;
        const double Step = 8;
        var inView = (scroller.ViewportHeight + Step) / (first.ActualHeight + Step);
        return FormattableString.Invariant($"row {first.ActualHeight:0.#}, {inView:0.0} in view");
    }

    // Two settle rounds after the screen is loaded (the resize, then the VisualState setters it triggers), then until three
    // readings in a row agree. A screen that never stops is an error, not a guess.
    private static async Task<FrameworkElement> SettledAsync(FrameworkElement content, ProbeScreen screen)
    {
        FrameworkElement? root = null;
        await UntilAsync(
            () =>
            {
                content.UpdateLayout();
                root = Find(content, screen.IsRoot) as FrameworkElement;
                return root is { IsLoaded: true, ActualWidth: > 0 } && IsShown(root, content);
            },
            "the screen");
        await Task.Delay(SettleDelayMs);
        content.UpdateLayout();
        await Task.Delay(SettleDelayMs);
        content.UpdateLayout();
        var last = Signature(root!);
        var agreeing = 0;
        for (var round = 0; round < MaxSettleRounds; round++)
        {
            await Task.Delay(SettleDelayMs);
            content.UpdateLayout();
            var current = Signature(root!);
            agreeing = current == last ? agreeing + 1 : 0;
            if (agreeing == 2) return root!;
            last = current;
        }

        throw new TimeoutException("The screen did not settle.");
    }

    private static (int Count, double Sum) Signature(FrameworkElement root)
    {
        var (count, sum) = (0, 0.0);
        foreach (var (text, _) in Texts(root, string.Empty))
        {
            if (text.ActualHeight <= 0 || !IsShown(text, root)) continue;
            var origin = text.TransformToVisual(root).TransformPoint(new Point(0, 0));
            count++;
            sum += Math.Round(origin.X) + Math.Round(origin.Y) + Math.Round(text.ActualHeight);
        }

        return (count, sum);
    }

    private static List<QaLayoutText> Measure(FrameworkElement page)
    {
        var host = new Canvas { Opacity = 0, IsHitTestVisible = false };
        var popup = new Popup { XamlRoot = page.XamlRoot, Child = host, IsHitTestVisible = false, HorizontalOffset = -100000 };
        popup.IsOpen = true;
        try
        {
            var result = new List<QaLayoutText>();
            foreach (var (text, path) in Texts(page, page.GetType().Name))
            {
                if (text.ActualWidth <= 0 || text.ActualHeight <= 0 || !IsShown(text, page)) continue;
                var origin = text.TransformToVisual(page).TransformPoint(new Point(0, 0));
                if (origin.X < ParkedAt || origin.Y < ParkedAt) continue;
                var (clip, clipPath) = ClippingAncestor(text, page, path);
                var clipOrigin = clip?.TransformToVisual(page).TransformPoint(new Point(0, 0));
                result.Add(new(
                    path, origin.X, origin.Y, text.ActualWidth, text.ActualHeight,
                    RequiredHeight(host, text, QaLayoutProbeAnalysis.MeasureWidth(text.ActualWidth)),
                    RequiredHeight(host, text, text.ActualWidth), text.FontSize, NaturalLineHeight(host, text),
                    text.LineHeight, text.MaxLines, text.IsTextTrimmed,
                    text.TextWrapping == TextWrapping.NoWrap ? RequiredWidth(host, text) : double.NaN,
                    clipOrigin?.X ?? double.NaN, clipOrigin?.Y ?? double.NaN,
                    clip?.ActualWidth ?? double.NaN, clip?.ActualHeight ?? double.NaN, clipPath,
                    Area(text, page, path), BehindModal(text, page)));
            }

            return result;
        }
        finally
        {
            popup.IsOpen = false;
            popup.Child = null;
        }
    }

    // SVA-21 PR B: the part of the page the person sees across, in the texts' coordinates: the viewport of the page's
    // scroller (horizontal scrolling is off, so nothing past it can be reached), else the page itself.
    private static (double Left, double Width) VisibleArea(FrameworkElement page)
    {
        if (page is UserControl { Content: ScrollViewer { ViewportWidth: > 0 } scroller })
        {
            var origin = scroller.TransformToVisual(page).TransformPoint(new Point(0, 0));
            return (origin.X, scroller.ViewportWidth);
        }

        return (0, page.ActualWidth);
    }

    // SVA-73: the page's bounds cut by the viewport of every scroller between the text and the page. An axis a scroller moves
    // is marked, since a text outside the area there can still be scrolled to.
    private static QaLayoutArea Area(TextBlock text, FrameworkElement page, string textPath)
    {
        var (left, top, right, bottom) = (0.0, 0.0, page.ActualWidth, page.ActualHeight);
        var (across, down) = (false, false);
        string? nearest = null;
        var scrollers = new List<QaLayoutScroller>();
        var depth = 0;
        for (var current = VisualTreeHelper.GetParent(text); current is not null && !ReferenceEquals(current, page); current = VisualTreeHelper.GetParent(current))
        {
            depth++;
            if (current is not ScrollViewer { ViewportWidth: > 0 } scroller) continue;
            nearest ??= AncestorPath(textPath, depth);
            var origin = scroller.TransformToVisual(page).TransformPoint(new Point(0, 0));
            left = Math.Max(left, origin.X);
            top = Math.Max(top, origin.Y);
            right = Math.Min(right, origin.X + scroller.ViewportWidth);
            bottom = Math.Min(bottom, origin.Y + scroller.ViewportHeight);
            across |= scroller.HorizontalScrollMode != ScrollMode.Disabled && scroller.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled;
            var scrollsDown = scroller.VerticalScrollMode != ScrollMode.Disabled && scroller.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled;
            down |= scrollsDown;
            scrollers.Add(new(origin.Y, scroller.ViewportHeight, scrollsDown));
        }

        return new(left, top, right - left, bottom - top, across, down, nearest, QaLayoutProbeAnalysis.ScrollerShows(scrollers, page.ActualHeight));
    }

    // SVA-73: the page behind an open modal layer (the editor's import dialog) is an inert SaInertHost.
    private static bool BehindModal(TextBlock text, UIElement page)
    {
        for (var current = VisualTreeHelper.GetParent(text); current is not null && !ReferenceEquals(current, page); current = VisualTreeHelper.GetParent(current))
        {
            if (current is SaInertHost { IsInert: true }) return true;
        }

        return false;
    }

    // A live clone (inside the popup, so the system text scale applies to it) without MaxHeight or a parent's limit.
    private static double RequiredHeight(Canvas host, TextBlock text, double width)
    {
        var clone = Clone(text, text.LineHeight);
        return MeasureIn(host, clone, width);
    }

    // The one-line width of a text that does not wrap, from a live clone with no width limit.
    private static double RequiredWidth(Canvas host, TextBlock text)
    {
        var clone = Clone(text, text.LineHeight);
        host.Children.Add(clone);
        try
        {
            clone.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return clone.DesiredSize.Width;
        }
        finally
        {
            host.Children.Remove(clone);
        }
    }

    // SVA-21 PR A: the nearest ancestor below the page that cuts what sticks out of it: one with a fixed size (Width,
    // Height, MaxWidth or MaxHeight set) or a Clip. A scroller ends the search: what it holds scrolls, it is not cut.
    // SVA-73: a Canvas with no Clip is passed over (QaLayoutProbeAnalysis.CuttingAncestor).
    // The path is the ancestor's prefix of the text's own path (element names only, no text).
    private static (FrameworkElement? Element, string? Path) ClippingAncestor(TextBlock text, UIElement page, string textPath)
    {
        var ancestors = new List<(DependencyObject Node, QaLayoutAncestor Shape)>();
        for (var current = VisualTreeHelper.GetParent(text); current is not null && !ReferenceEquals(current, page); current = VisualTreeHelper.GetParent(current))
        {
            var element = current as FrameworkElement;
            ancestors.Add((current, new(
                current is ScrollViewer or ScrollContentPresenter, current is Canvas,
                element?.Clip is not null, element is not null && IsFixed(element))));
        }

        var index = QaLayoutProbeAnalysis.CuttingAncestor([.. ancestors.Select(a => a.Shape)]);
        return index < 0 || ancestors[index].Node is not FrameworkElement cut
            ? (null, null)
            : (cut, AncestorPath(textPath, index + 1));
    }

    private static bool IsFixed(FrameworkElement element) =>
        double.IsFinite(element.Width) || double.IsFinite(element.Height)
        || double.IsFinite(element.MaxWidth) || double.IsFinite(element.MaxHeight);

    private static string AncestorPath(string textPath, int depth)
    {
        var end = textPath.Length;
        for (var i = 0; i < depth && end > 0; i++) end = textPath.LastIndexOf('/', end - 1);
        return end > 0 ? textPath[..end] : textPath;
    }

    private static double NaturalLineHeight(Canvas host, TextBlock text)
    {
        var clone = Clone(text, 0);
        clone.Text = "Mg";
        clone.TextWrapping = TextWrapping.NoWrap;
        return MeasureIn(host, clone, double.PositiveInfinity);
    }

    private static double MeasureIn(Canvas host, TextBlock clone, double width)
    {
        host.Children.Add(clone);
        try
        {
            clone.Measure(new Size(width, double.PositiveInfinity));
            return clone.DesiredSize.Height;
        }
        finally
        {
            host.Children.Remove(clone);
        }
    }

    private static TextBlock Clone(TextBlock text, double lineHeight) => new()
    {
        Text = text.Text,
        FontFamily = text.FontFamily,
        FontSize = text.FontSize,
        FontWeight = text.FontWeight,
        FontStyle = text.FontStyle,
        FontStretch = text.FontStretch,
        CharacterSpacing = text.CharacterSpacing,
        TextWrapping = text.TextWrapping,
        LineHeight = lineHeight,
        LineStackingStrategy = text.LineStackingStrategy,
        TextLineBounds = text.TextLineBounds,
        OpticalMarginAlignment = text.OpticalMarginAlignment,
        Padding = text.Padding,
        IsTextScaleFactorEnabled = text.IsTextScaleFactorEnabled,
    };

    private static bool IsShown(UIElement element, UIElement page)
    {
        for (DependencyObject? current = element; current is not null && !ReferenceEquals(current, page); current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement { Visibility: Visibility.Collapsed } or UIElement { Opacity: 0 }) return false;
        }

        return true;
    }

    private static IEnumerable<(TextBlock Text, string Path)> Texts(DependencyObject node, string path)
    {
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            var childPath = $"{path}/{Segment(child, i)}";
            if (child is TextBlock text)
            {
                yield return (text, childPath);
            }

            foreach (var nested in Texts(child, childPath))
            {
                yield return nested;
            }
        }
    }

    // Type, then x:Name or AutomationId when there is one, else the child index: stable across languages, no text.
    private static string Segment(DependencyObject node, int index)
    {
        var id = node is FrameworkElement element
            ? !string.IsNullOrEmpty(element.Name) ? element.Name : AutomationProperties.GetAutomationId(element)
            : null;
        return string.IsNullOrEmpty(id)
            ? $"{node.GetType().Name}[{index.ToString(CultureInfo.InvariantCulture)}]"
            : $"{node.GetType().Name}#{id}";
    }

    private static DependencyObject? Find(DependencyObject node, Func<DependencyObject, bool> matches)
    {
        if (matches(node)) return node;
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            if (Find(VisualTreeHelper.GetChild(node, i), matches) is { } found) return found;
        }

        return null;
    }

    private static void Write(QaLayoutProbeReport report)
    {
        var directory = QaStartupIsolation.DefaultRoot();
        if (QaPathSafety.CrossesReparsePoint(directory))
        {
            throw new InvalidOperationException($"Refusing to write the QA report through a reparse point: {directory}");
        }

        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, QaLayoutProbePolicy.ReportFileName),
            JsonSerializer.Serialize(report, QaLayoutProbeReport.JsonOptions));
    }

    private static string Now() => DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
}
