using System.ComponentModel;
using System.Runtime.InteropServices;
using Brightstar.Core.Actions;
using Brightstar.Core.Configuration;
using Brightstar.Core.Interop;
using Brightstar.Core.Models;

namespace Brightstar.Core.Input;

/// <summary>SendInput-based mouse and keyboard engine. Every injected event carries <see cref="BrightstarExtraInfo"/>.</summary>
public sealed class InputEngine : IInputEngine
{
    /// <summary>"BSTAR" as a 64-bit extra-info tag for all synthetic Brightstar events.</summary>
    public const ulong BrightstarExtraInfo = 0x4253544152UL;

    private const int MoveSettleMs = 30;
    private const int ClickHoldMs = 26;
    private const int DoubleClickGapMs = 70;
    private const int HotkeyHoldMs = 16;
    private const int TypeCharDelayMs = 3;

    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkAltMenu = 0x12;
    private const int VkLWin = 0x5B;
    private const int VkLShift = 0xA0;
    private const int VkLControl = 0xA2;
    private const int VkLMenu = 0xA4;
    private const int VkVolumeMute = 0xAD;
    private const int VkVolumeDown = 0xAE;
    private const int VkVolumeUp = 0xAF;

    private readonly object _sendGate = new();
    private readonly HeldInputTracker _held;

    public InputEngine(HeldInputTracker? heldTracker = null)
    {
        _held = heldTracker ?? new HeldInputTracker();
    }

    public HeldInputTracker Held => _held;

    public Task MoveAsync(ScreenPoint point, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sendGate)
        {
            SendAbsoluteMoveLocked(point);
        }

        return Task.CompletedTask;
    }

    public async Task ClickAsync(ScreenPoint point, CancellationToken cancellationToken = default)
    {
        await ClickCoreAsync(point, NativeInput.MOUSEEVENTF_LEFTDOWN, NativeInput.MOUSEEVENTF_LEFTUP, HeldMouseButton.Left, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task DoubleClickAsync(ScreenPoint point, CancellationToken cancellationToken = default)
    {
        await ClickCoreAsync(point, NativeInput.MOUSEEVENTF_LEFTDOWN, NativeInput.MOUSEEVENTF_LEFTUP, HeldMouseButton.Left, cancellationToken)
            .ConfigureAwait(false);
        await Task.Delay(DoubleClickGapMs, cancellationToken).ConfigureAwait(false);
        await ClickCoreAsync(point, NativeInput.MOUSEEVENTF_LEFTDOWN, NativeInput.MOUSEEVENTF_LEFTUP, HeldMouseButton.Left, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task RightClickAsync(ScreenPoint point, CancellationToken cancellationToken = default)
    {
        return ClickCoreAsync(point, NativeInput.MOUSEEVENTF_RIGHTDOWN, NativeInput.MOUSEEVENTF_RIGHTUP, HeldMouseButton.Right, cancellationToken);
    }

    public async Task ScrollAsync(
        ScreenPoint? point,
        int verticalNotches,
        int horizontalNotches = 0,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (point is not null)
        {
            lock (_sendGate)
            {
                SendAbsoluteMoveLocked(point.Value);
            }

            await Task.Delay(MoveSettleMs, cancellationToken).ConfigureAwait(false);
        }

        if (verticalNotches != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sendGate)
            {
                SendMouseLocked(
                    NativeInput.MOUSEEVENTF_WHEEL,
                    0,
                    0,
                    unchecked((uint)(verticalNotches * NativeInput.WHEEL_DELTA)));
            }

            await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }

        if (horizontalNotches != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sendGate)
            {
                SendMouseLocked(
                    NativeInput.MOUSEEVENTF_HWHEEL,
                    0,
                    0,
                    unchecked((uint)(horizontalNotches * NativeInput.WHEEL_DELTA)));
            }
        }
    }

    public async Task HotkeyAsync(HotkeyGesture gesture, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var modifierKeys = new List<int>(4);
        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Control)) modifierKeys.Add(VkLControl);
        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Shift)) modifierKeys.Add(VkLShift);
        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Alt)) modifierKeys.Add(VkLMenu);
        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Windows)) modifierKeys.Add(VkLWin);

        var inputs = new List<NativeInput.INPUT>(modifierKeys.Count * 2 + 2);
        foreach (var modifier in modifierKeys)
        {
            inputs.Add(CreateVirtualKeyInput(modifier, keyUp: false));
        }

        inputs.Add(CreateVirtualKeyInput(gesture.VirtualKey, keyUp: false));
        inputs.Add(CreateVirtualKeyInput(gesture.VirtualKey, keyUp: true));

        for (var i = modifierKeys.Count - 1; i >= 0; i--)
        {
            inputs.Add(CreateVirtualKeyInput(modifierKeys[i], keyUp: true));
        }

        lock (_sendGate)
        {
            SendInputsLocked(inputs.ToArray());
        }

        await Task.Delay(HotkeyHoldMs, cancellationToken).ConfigureAwait(false);
    }

    public async Task VolumeAsync(VolumeCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var virtualKey = command switch
        {
            VolumeCommand.Up => VkVolumeUp,
            VolumeCommand.Down => VkVolumeDown,
            _ => VkVolumeMute
        };

        lock (_sendGate)
        {
            SendInputsLocked(
            [
                CreateVirtualKeyInput(virtualKey, keyUp: false),
                CreateVirtualKeyInput(virtualKey, keyUp: true)
            ]);
        }

        await Task.Delay(HotkeyHoldMs, cancellationToken).ConfigureAwait(false);
    }

    public async Task TypeTextAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);

        foreach (var ch in text)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (ch == '\r')
            {
                continue;
            }

            if (ch == '\n' || ch == '\t')
            {
                var vk = ch == '\n' ? 0x0D : 0x09;
                lock (_sendGate)
                {
                    SendInputsLocked(
                    [
                        CreateVirtualKeyInput(vk, keyUp: false),
                        CreateVirtualKeyInput(vk, keyUp: true)
                    ]);
                }
            }
            else
            {
                lock (_sendGate)
                {
                    SendInputsLocked(
                    [
                        CreateUnicodeInput(ch, keyUp: false),
                        CreateUnicodeInput(ch, keyUp: true)
                    ]);
                }
            }

            await Task.Delay(TypeCharDelayMs, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Releases every key and mouse button tracked as held. Safe to call from an emergency handler;
    /// exceptions are swallowed so all remaining holds still get a matching release event.
    /// </summary>
    public void ReleaseAll()
    {
        lock (_sendGate)
        {
            var (keys, buttons) = _held.Snapshot();

            foreach (var button in buttons)
            {
                var upFlag = button switch
                {
                    HeldMouseButton.Left => NativeInput.MOUSEEVENTF_LEFTUP,
                    HeldMouseButton.Right => NativeInput.MOUSEEVENTF_RIGHTUP,
                    HeldMouseButton.Middle => NativeInput.MOUSEEVENTF_MIDDLEUP,
                    _ => 0u
                };

                if (upFlag == 0) continue;

                try
                {
                    SendMouseLocked(upFlag, 0, 0, 0);
                }
                catch
                {
                    // Best effort during emergency release.
                }
            }

            foreach (var key in keys)
            {
                try
                {
                    SendInputsLocked([CreateVirtualKeyInput(key, keyUp: true)]);
                }
                catch
                {
                    // Best effort during emergency release.
                }
            }

            _held.Clear();
        }
    }

    private async Task ClickCoreAsync(
        ScreenPoint point,
        uint downFlag,
        uint upFlag,
        HeldMouseButton button,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sendGate)
        {
            SendAbsoluteMoveLocked(point);
        }

        await Task.Delay(MoveSettleMs, cancellationToken).ConfigureAwait(false);

        lock (_sendGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SendMouseLocked(downFlag, 0, 0, 0);
            _held.PressMouse(button);
        }

        try
        {
            await Task.Delay(ClickHoldMs, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_sendGate)
            {
                try
                {
                    SendMouseLocked(upFlag, 0, 0, 0);
                }
                finally
                {
                    _held.ReleaseMouse(button);
                }
            }
        }
    }

    private void SendAbsoluteMoveLocked(ScreenPoint point)
    {
        int left = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int top = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int width = Math.Max(2, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN));
        int height = Math.Max(2, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN));

        int dx = (int)Math.Clamp(Math.Round((point.X - left) * 65535.0 / (width - 1), MidpointRounding.AwayFromZero), 0, 65535);
        int dy = (int)Math.Clamp(Math.Round((point.Y - top) * 65535.0 / (height - 1), MidpointRounding.AwayFromZero), 0, 65535);

        SendMouseLocked(
            NativeInput.MOUSEEVENTF_MOVE | NativeInput.MOUSEEVENTF_ABSOLUTE | NativeInput.MOUSEEVENTF_VIRTUALDESK,
            dx,
            dy,
            0);
    }

    private static void SendMouseLocked(uint flags, int dx, int dy, uint mouseData)
    {
        var input = new NativeInput.INPUT
        {
            type = NativeInput.INPUT_MOUSE,
            U = new NativeInput.InputUnion
            {
                mi = new NativeInput.MOUSEINPUT
                {
                    dx = dx,
                    dy = dy,
                    mouseData = mouseData,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = unchecked((nuint)BrightstarExtraInfo)
                }
            }
        };

        SendInputsLocked([input]);
    }

    private static NativeInput.INPUT CreateVirtualKeyInput(int virtualKey, bool keyUp)
    {
        var flags = (IsExtendedKey(virtualKey) ? NativeInput.KEYEVENTF_EXTENDEDKEY : 0u) |
                    (keyUp ? NativeInput.KEYEVENTF_KEYUP : 0u);

        return new NativeInput.INPUT
        {
            type = NativeInput.INPUT_KEYBOARD,
            U = new NativeInput.InputUnion
            {
                ki = new NativeInput.KEYBDINPUT
                {
                    wVk = (ushort)virtualKey,
                    wScan = 0,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = unchecked((nuint)BrightstarExtraInfo)
                }
            }
        };
    }

    private static NativeInput.INPUT CreateUnicodeInput(char character, bool keyUp)
    {
        return new NativeInput.INPUT
        {
            type = NativeInput.INPUT_KEYBOARD,
            U = new NativeInput.InputUnion
            {
                ki = new NativeInput.KEYBDINPUT
                {
                    wVk = 0,
                    wScan = character,
                    dwFlags = NativeInput.KEYEVENTF_UNICODE | (keyUp ? NativeInput.KEYEVENTF_KEYUP : 0u),
                    time = 0,
                    dwExtraInfo = unchecked((nuint)BrightstarExtraInfo)
                }
            }
        };
    }

    private static bool IsExtendedKey(int virtualKey) => virtualKey is
        0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or
        0x2C or 0x2D or 0x2E or 0x5B or 0x5C or 0x5D or 0x5E or
        0x90 or 0xA3 or 0xA5 or 0xAD or 0xAE or 0xAF;

    private static void SendInputsLocked(NativeInput.INPUT[] inputs)
    {
        if (inputs.Length == 0) return;

        var sent = NativeInput.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeInput.INPUT>());
        if (sent != inputs.Length)
        {
            var error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, "SendInput wurde vom System abgelehnt.");
        }
    }
}
