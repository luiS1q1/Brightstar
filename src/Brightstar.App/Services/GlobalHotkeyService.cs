using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Brightstar.Core.Configuration;
using Brightstar.Core.Interop;

namespace Brightstar.App.Services;

/// <summary>Registers the command-palette hotkey with RegisterHotKey on a message-only window.</summary>
internal sealed class GlobalHotkeyService : IDisposable
{
    private const int HotkeyId = 0x4253; // "BS"
    private const uint ModNoRepeat = 0x4000;

    private readonly HwndSource _source;
    private readonly IntPtr _hwnd;
    private HotkeyGesture? _registered;
    private bool _disposed;

    public event Action? Pressed;

    public HotkeyGesture? RegisteredGesture => _registered;

    public GlobalHotkeyService()
    {
        var parameters = new HwndSourceParameters("BrightstarGlobalHotkeys")
        {
            ParentWindow = NativeMethods.HWND_MESSAGE,
            WindowStyle = 0
        };

        _source = new HwndSource(parameters);
        _hwnd = _source.Handle;
        _source.AddHook(WndProc);
    }

    /// <summary>Tries to register a new hotkey. On failure the previous hotkey is restored if possible.</summary>
    public bool TryRegister(HotkeyGesture gesture, out string? error)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        error = null;

        var previous = _registered;
        Unregister();

        if (NativeMethods.RegisterHotKey(_hwnd, HotkeyId, gesture.Win32Modifiers | ModNoRepeat, (uint)gesture.VirtualKey))
        {
            _registered = gesture;
            return true;
        }

        var code = Marshal.GetLastWin32Error();
        error = new Win32Exception(code).Message;

        if (previous is HotkeyGesture oldGesture &&
            NativeMethods.RegisterHotKey(_hwnd, HotkeyId, oldGesture.Win32Modifiers | ModNoRepeat, (uint)oldGesture.VirtualKey))
        {
            _registered = oldGesture;
        }

        return false;
    }

    public void Unregister()
    {
        if (_registered is null)
        {
            return;
        }

        NativeMethods.UnregisterHotKey(_hwnd, HotkeyId);
        _registered = null;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt64() == HotkeyId)
        {
            handled = true;
            Pressed?.Invoke();
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Pressed = null;
        Unregister();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}
