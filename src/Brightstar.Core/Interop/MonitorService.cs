using System.Runtime.InteropServices;
using Brightstar.Core.Models;

namespace Brightstar.Core.Interop;

/// <summary>Enumerates monitors and resolves the active monitor in physical pixels (Per-Monitor DPI v2).</summary>
public static class MonitorService
{
    public static IReadOnlyList<MonitorInfo> GetAllMonitors()
    {
        var handles = new List<IntPtr>();
        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hMonitor, _, _, _) =>
        {
            handles.Add(hMonitor);
            return true;
        }, IntPtr.Zero);

        var monitors = new List<MonitorInfo>(handles.Count);
        foreach (var handle in handles)
        {
            var info = FromHandle(handle);
            if (info is not null)
            {
                monitors.Add(info);
            }
        }

        return monitors;
    }

    public static MonitorInfo GetPrimaryMonitor()
    {
        var handle = NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = 0, Y = 0 }, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
        return FromHandle(handle) ?? FirstOrFallback();
    }

    public static MonitorInfo GetMonitorForWindow(IntPtr hwnd)
    {
        var handle = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        return FromHandle(handle) ?? GetPrimaryMonitor();
    }

    public static MonitorInfo GetMonitorForPoint(ScreenPoint point)
    {
        var handle = NativeMethods.MonitorFromPoint(
            new NativeMethods.POINT { X = point.X, Y = point.Y },
            NativeMethods.MONITOR_DEFAULTTONEAREST);
        return FromHandle(handle) ?? GetPrimaryMonitor();
    }

    /// <summary>
    /// The monitor with the foreground window. If Brightstar itself owns the foreground window,
    /// the monitor under the mouse cursor is used instead.
    /// </summary>
    public static MonitorInfo GetActiveMonitor()
    {
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground != IntPtr.Zero)
        {
            _ = NativeMethods.GetWindowThreadProcessId(foreground, out var processId);
            if (processId != Environment.ProcessId)
            {
                return GetMonitorForWindow(foreground);
            }
        }

        return GetMonitorForPoint(GetCursorPosition());
    }

    public static ScreenPoint GetCursorPosition()
    {
        return NativeMethods.GetCursorPos(out var pt)
            ? new ScreenPoint(pt.X, pt.Y)
            : new ScreenPoint(0, 0);
    }

    public static MonitorInfo FromHandle(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return FirstOrFallback();
        }

        var info = new NativeMethods.MONITORINFOEX
        {
            cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>()
        };

        if (!NativeMethods.GetMonitorInfoW(handle, ref info))
        {
            return FirstOrFallback();
        }

        var bounds = new ScreenRect(
            info.rcMonitor.Left,
            info.rcMonitor.Top,
            info.rcMonitor.Width,
            info.rcMonitor.Height);
        var work = new ScreenRect(
            info.rcWork.Left,
            info.rcWork.Top,
            info.rcWork.Width,
            info.rcWork.Height);

        var dpi = GetDpi(handle);
        return new MonitorInfo(
            handle,
            info.GetDeviceName(),
            bounds,
            work,
            dpi,
            (info.dwFlags & NativeMethods.MONITORINFOF_PRIMARY) != 0);
    }

    private static uint GetDpi(IntPtr monitorHandle)
    {
        try
        {
            if (NativeMethods.GetDpiForMonitor(monitorHandle, NativeMethods.MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 && dpiX > 0)
            {
                return dpiX;
            }
        }
        catch (DllNotFoundException)
        {
            // Older Windows versions: fall through to the device-context fallback.
        }
        catch (EntryPointNotFoundException)
        {
        }

        var hdc = NativeMethods.GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return 96;
        try
        {
            var dpi = NativeMethods.GetDeviceCaps(hdc, NativeMethods.LOGPIXELSX);
            return dpi > 0 ? (uint)dpi : 96u;
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    private static MonitorInfo FirstOrFallback()
    {
        var width = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN));
        var height = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN));
        var x = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        var y = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        var rect = new ScreenRect(x, y, width, height);
        return new MonitorInfo(IntPtr.Zero, string.Empty, rect, rect, 96, true);
    }
}
