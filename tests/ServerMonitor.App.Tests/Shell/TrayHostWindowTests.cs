using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging.Abstractions;
using ServerMonitor.App.Shell.Tray;

namespace ServerMonitor.App.Tests.Shell;

/// <summary>
/// SVA-43: the window class is registered once per process, so a second <see cref="TrayHostWindow"/> (the
/// tray service's retry) shares the first registration. Its messages must reach the second instance, never
/// the disposed first one.
/// </summary>
public sealed class TrayHostWindowTests
{
    [Fact]
    public void A_window_created_after_another_was_disposed_receives_its_own_messages()
    {
        var first = new TrayHostWindow(NullLogger.Instance);
        var firstDpis = new List<uint>();
        first.DpiChanged += (_, dpi) => firstDpis.Add(dpi);
        first.Dispose();

        using var second = new TrayHostWindow(NullLogger.Instance);
        var secondDpis = new List<uint>();
        second.DpiChanged += (_, dpi) => secondDpis.Add(dpi);

        SendMessageW(second.Handle, NativeTrayInterop.WM_DPICHANGED, 144, 0);

        Assert.Equal([144u], secondDpis);
        Assert.Empty(firstDpis);
    }

    [Fact]
    public void Two_live_windows_each_receive_only_their_own_messages()
    {
        using var first = new TrayHostWindow(NullLogger.Instance);
        using var second = new TrayHostWindow(NullLogger.Instance);
        var firstDpis = new List<uint>();
        var secondDpis = new List<uint>();
        first.DpiChanged += (_, dpi) => firstDpis.Add(dpi);
        second.DpiChanged += (_, dpi) => secondDpis.Add(dpi);

        SendMessageW(first.Handle, NativeTrayInterop.WM_DPICHANGED, 120, 0);
        SendMessageW(second.Handle, NativeTrayInterop.WM_DPICHANGED, 144, 0);

        Assert.Equal([120u], firstDpis);
        Assert.Equal([144u], secondDpis);
    }

    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint hWnd, uint msg, nint wParam, nint lParam);
}
