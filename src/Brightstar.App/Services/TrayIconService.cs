using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Brightstar.Core.Diagnostics;
using Brightstar.Core.Interop;

namespace Brightstar.App.Services;

/// <summary>
/// System tray icon built directly on Shell_NotifyIcon with a message-only window.
/// Menu items: UI testen, Dry-Run starten, Einstellungen…, Beenden.
/// </summary>
internal sealed class TrayIconService : IDisposable
{
    private const uint IconId = 1;
    private const int IconSize = 32;

    private readonly HwndSource _source;
    private readonly IntPtr _hwnd;
    private readonly IntPtr _iconHandle;
    private readonly bool _ownsIcon;
    private bool _added;
    private bool _disposed;

    public event Action? PreviewRequested;
    public event Action? DryRunRequested;
    public event Action? SettingsRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        var parameters = new HwndSourceParameters("BrightstarTray")
        {
            ParentWindow = NativeMethods.HWND_MESSAGE,
            WindowStyle = 0
        };

        _source = new HwndSource(parameters);
        _hwnd = _source.Handle;
        _source.AddHook(WndProc);

        (_iconHandle, _ownsIcon) = LoadTrayIcon();

        var data = CreateIconData();
        if (!NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_ADD, ref data))
        {
            var error = Marshal.GetLastWin32Error();
            Cleanup();
            throw new Win32Exception(error, "Das Tray-Icon konnte nicht hinzugefügt werden.");
        }

        _added = true;

        var versionData = CreateIconData();
        versionData.uFlags = 0;
        versionData.uTimeoutOrVersion = NativeMethods.NOTIFYICON_VERSION_4;
        NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_SETVERSION, ref versionData);

        AppLog.Info("Tray-Icon hinzugefügt.");
    }

    private (IntPtr Handle, bool OwnsHandle) LoadTrayIcon()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "brightstar.ico");
        if (File.Exists(iconPath))
        {
            var handle = NativeMethods.LoadImageW(
                IntPtr.Zero,
                iconPath,
                NativeMethods.IMAGE_ICON,
                IconSize,
                IconSize,
                NativeMethods.LR_LOADFROMFILE);

            if (handle != IntPtr.Zero)
            {
                return (handle, true);
            }
        }

        AppLog.Warn("Eigenes Tray-Icon nicht gefunden; Fallback auf Standard-Icon.");
        return (NativeMethods.LoadIconW(IntPtr.Zero, new IntPtr(NativeMethods.IDI_APPLICATION)), false);
    }

    private NativeMethods.NOTIFYICONDATAW CreateIconData()
    {
        var data = new NativeMethods.NOTIFYICONDATAW
        {
            cbSize = Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = IconId,
            uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP | NativeMethods.NIF_SHOWTIP,
            uCallbackMessage = NativeMethods.TrayCallbackMessage,
            hIcon = _iconHandle,
            szTip = "Brightstar",
            dwState = 0,
            dwStateMask = 0,
            szInfo = string.Empty,
            uTimeoutOrVersion = 0,
            szInfoTitle = string.Empty,
            dwInfoFlags = 0,
            guidItem = Guid.Empty,
            hBalloonIcon = IntPtr.Zero
        };

        return data;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != NativeMethods.TrayCallbackMessage || _disposed)
        {
            return IntPtr.Zero;
        }

        var notification = unchecked((int)(lParam.ToInt64() & 0xFFFF));
        if (notification == NativeMethods.WM_CONTEXTMENU ||
            notification == NativeMethods.NIN_SELECT ||
            notification == NativeMethods.NIN_KEYSELECT ||
            notification == 0x0205 || // legacy WM_RBUTTONUP
            notification == 0x0202)   // legacy WM_LBUTTONUP
        {
            handled = true;
            ShowContextMenu();
        }

        return IntPtr.Zero;
    }

    private void ShowContextMenu()
    {
        if (_disposed) return;

        var menu = new ContextMenu
        {
            Style = (Style)Application.Current.FindResource("TrayMenu"),
            Placement = PlacementMode.MousePoint,
            StaysOpen = false
        };

        menu.Items.Add(CreateItem("UI testen", () => PreviewRequested?.Invoke()));
        menu.Items.Add(CreateItem("Dry-Run starten", () => DryRunRequested?.Invoke()));
        menu.Items.Add(CreateSeparator());
        menu.Items.Add(CreateItem("Einstellungen…", () => SettingsRequested?.Invoke()));
        menu.Items.Add(CreateSeparator());
        menu.Items.Add(CreateItem("Beenden", () => ExitRequested?.Invoke()));

        menu.IsOpen = true;
    }

    private static MenuItem CreateItem(string header, Action action)
    {
        var item = new MenuItem
        {
            Header = header,
            Style = (Style)Application.Current.FindResource("TrayMenuItem")
        };
        item.Click += (_, _) => action();
        return item;
    }

    private static Separator CreateSeparator()
    {
        return new Separator
        {
            Style = (Style)Application.Current.FindResource("TraySeparator")
        };
    }

    private void Cleanup()
    {
        if (_added)
        {
            _added = false;
            var data = CreateIconData();
            data.uFlags = 0;
            NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_DELETE, ref data);
        }

        _source.RemoveHook(WndProc);
        _source.Dispose();

        if (_ownsIcon && _iconHandle != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_iconHandle);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        PreviewRequested = null;
        DryRunRequested = null;
        SettingsRequested = null;
        ExitRequested = null;

        Cleanup();
        AppLog.Info("Tray-Icon entfernt.");
    }
}
