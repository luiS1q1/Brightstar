using System.Windows;
using System.Windows.Interop;
using Brightstar.Core.Interop;
using Brightstar.Core.Models;

namespace Brightstar.App.Overlays;

/// <summary>Positions WPF windows with exact physical-pixel rectangles from monitor data.</summary>
internal static class WindowPlacement
{
    public static void PlaceTopCentered(
        IntPtr hwnd,
        MonitorInfo monitor,
        double canvasWidthDip,
        double canvasHeightDip,
        double topOffsetDip,
        bool topmost = true,
        bool noActivate = true)
    {
        var bounds = OverlayPlacementMath.TopCenteredWindowBounds(monitor, canvasWidthDip, canvasHeightDip, topOffsetDip);
        SetPhysicalBounds(hwnd, bounds.X, bounds.Y, bounds.Width, bounds.Height, topmost, noActivate);
    }

    public static void CenterOnMonitor(
        IntPtr hwnd,
        MonitorInfo monitor,
        double widthDip,
        double heightDip,
        bool topmost = false,
        bool noActivate = false)
    {
        var bounds = OverlayPlacementMath.CenteredWindowBounds(monitor, widthDip, heightDip);
        SetPhysicalBounds(hwnd, bounds.X, bounds.Y, bounds.Width, bounds.Height, topmost, noActivate);
    }

    public static void SetPhysicalBounds(
        IntPtr hwnd,
        int x,
        int y,
        int widthPx,
        int heightPx,
        bool topmost,
        bool noActivate,
        bool show = false)
    {
        if (hwnd == IntPtr.Zero) return;

        var flags = NativeMethods.SWP_NOOWNERZORDER;
        if (noActivate) flags |= NativeMethods.SWP_NOACTIVATE;
        if (show) flags |= NativeMethods.SWP_SHOWWINDOW;

        NativeMethods.SetWindowPos(
            hwnd,
            topmost ? NativeMethods.HWND_TOPMOST : IntPtr.Zero,
            x,
            y,
            widthPx,
            heightPx,
            flags);
    }

    /// <summary>Adds WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_NOACTIVATE (+ toolwindow).</summary>
    public static void MakeClickThroughOverlay(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;

        var extendedStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        extendedStyle |= NativeMethods.WS_EX_TRANSPARENT |
                         NativeMethods.WS_EX_LAYERED |
                         NativeMethods.WS_EX_TOPMOST |
                         NativeMethods.WS_EX_NOACTIVATE |
                         NativeMethods.WS_EX_TOOLWINDOW;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(extendedStyle));

        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            0,
            0,
            0,
            0,
            NativeMethods.SWP_NOMOVE |
            NativeMethods.SWP_NOSIZE |
            NativeMethods.SWP_NOACTIVATE |
            NativeMethods.SWP_NOOWNERZORDER |
            NativeMethods.SWP_FRAMECHANGED);
    }

    public static void MakeToolWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;

        var extendedStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        extendedStyle |= NativeMethods.WS_EX_TOOLWINDOW;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(extendedStyle));
    }

    public static void ParkOffScreen(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -32000d;
        window.Top = -32000d;
    }

    public static IntPtr GetHandle(Window window) => new WindowInteropHelper(window).Handle;
}
