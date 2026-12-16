using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Brightstar.Core.Interop;

namespace Brightstar.Core.Hotkeys;

public readonly record struct KeyboardHookEventArgs(
    int VirtualKey,
    bool IsKeyDown,
    bool IsKeyUp,
    bool IsInjected,
    long TimestampMs,
    ulong ExtraInfo);

/// <summary>
/// Global WH_KEYBOARD_LL hook. Runs on the thread that installed it (the WPF UI thread).
/// The handler must return quickly; return true to swallow the key event.
/// </summary>
public sealed class LowLevelKeyboardHook : IDisposable
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private NativeMethods.LowLevelKeyboardProc? _callback;
    private IntPtr _hookHandle;
    private bool _disposed;

    /// <summary>Return true from the handler to swallow the event. Exceptions are caught inside the hook.</summary>
    public Func<KeyboardHookEventArgs, bool>? Handler { get; set; }

    public bool IsInstalled => _hookHandle != IntPtr.Zero;

    public void Install()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_hookHandle != IntPtr.Zero)
        {
            return;
        }

        _callback = HookCallback;
        _hookHandle = NativeMethods.SetWindowsHookExW(
            NativeMethods.WH_KEYBOARD_LL,
            _callback,
            NativeMethods.GetModuleHandleW(null),
            0);

        if (_hookHandle == IntPtr.Zero)
        {
            _callback = null;
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Der Low-Level-Keyboard-Hook konnte nicht installiert werden.");
        }
    }

    public void Uninstall()
    {
        if (_hookHandle == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.UnhookWindowsHookEx(_hookHandle);
        _hookHandle = IntPtr.Zero;
        _callback = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Uninstall();
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                var message = unchecked((int)wParam.ToInt64());
                var isDown = message == NativeMethods.WM_KEYDOWN || message == NativeMethods.WM_SYSKEYDOWN;
                var isUp = message == NativeMethods.WM_KEYUP || message == NativeMethods.WM_SYSKEYUP;

                if (isDown || isUp)
                {
                    var data = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                    var args = new KeyboardHookEventArgs(
                        unchecked((int)data.vkCode),
                        isDown,
                        isUp,
                        (data.flags & NativeMethods.LLKHF_INJECTED) != 0,
                        _clock.ElapsedMilliseconds,
                        unchecked((ulong)data.dwExtraInfo.ToInt64()));

                    if (Handler?.Invoke(args) == true)
                    {
                        return new IntPtr(1);
                    }
                }
            }
            catch
            {
                // Never let an exception break the global hook chain.
            }
        }

        return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }
}
