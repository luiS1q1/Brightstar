using System.Windows.Threading;
using Brightstar.Core.Configuration;
using Brightstar.Core.Hotkeys;
using Brightstar.Core.Input;
using Brightstar.Core.Interop;

namespace Brightstar.App.Services;

/// <summary>
/// Combines the RegisterHotKey command hotkey, the global low-level keyboard hook for
/// push-to-talk and the double-Esc emergency stop.
/// </summary>
internal sealed class HotkeyCoordinator : IDisposable
{
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;
    private const int VkLShift = 0xA0;
    private const int VkRShift = 0xA1;
    private const int VkLControl = 0xA2;
    private const int VkRControl = 0xA3;
    private const int VkLMenu = 0xA4;
    private const int VkRMenu = 0xA5;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;

    private readonly Dispatcher _dispatcher;
    private readonly LowLevelKeyboardHook _hook;
    private readonly DoubleEscapeDetector _escapeDetector = new(DoubleEscapeDetector.DefaultWindowMs);
    private readonly GlobalHotkeyService _commandHotkeys = new();

    private HotkeyGesture _pttGesture;
    private bool _pttHeld;
    private bool _disposed;

    public event Action? CommandPaletteRequested;
    public event Action? PushToTalkPressed;
    public event Action? PushToTalkReleased;
    public event Action? EmergencyStopRequested;

    public HotkeyGesture CommandGesture { get; private set; }

    public HotkeyGesture PttGesture => _pttGesture;

    public string? CommandHotkeyError { get; private set; }

    public HotkeyCoordinator(Dispatcher dispatcher, HotkeyGesture commandGesture, HotkeyGesture pttGesture)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        CommandGesture = commandGesture;
        _pttGesture = pttGesture;

        _commandHotkeys.Pressed += OnGlobalHotkeyPressed;
        if (!_commandHotkeys.TryRegister(commandGesture, out var commandError))
        {
            CommandHotkeyError = commandError;
        }

        _hook = new LowLevelKeyboardHook
        {
            Handler = OnHookKey
        };
        _hook.Install();
    }

    /// <summary>Applies new hotkeys. Returns false and keeps the previous mapping if registration fails.</summary>
    public bool ApplyHotkeys(HotkeyGesture commandGesture, HotkeyGesture pttGesture, out string? error)
    {
        error = null;
        if (commandGesture == pttGesture)
        {
            error = "Befehlszeile und Push-to-Talk dürfen nicht derselbe Hotkey sein.";
            return false;
        }

        if (!_commandHotkeys.TryRegister(commandGesture, out var commandError))
        {
            error = $"Befehlshotkey {commandGesture}: {commandError}";
            return false;
        }

        CommandGesture = commandGesture;
        _pttGesture = pttGesture;
        _pttHeld = false;
        CommandHotkeyError = null;
        return true;
    }

    private bool OnHookKey(KeyboardHookEventArgs e)
    {
        // Ignore only Brightstar's own tagged SendInput events so they cannot re-trigger hotkeys.
        if (_disposed || (e.IsInjected && e.ExtraInfo == InputEngine.BrightstarExtraInfo))
        {
            return false;
        }

        // Push-to-talk: hold the main key, release it to stop. Key auto-repeat is swallowed.
        if (_pttHeld && e.VirtualKey == _pttGesture.VirtualKey)
        {
            if (e.IsKeyDown)
            {
                return true;
            }

            if (e.IsKeyUp)
            {
                _pttHeld = false;
                Post(PushToTalkReleased);
                return true;
            }
        }

        // Double-Esc emergency stop. Esc is never swallowed, so normal Esc behavior keeps working.
        if (e.VirtualKey == DoubleEscapeDetector.VirtualKeyEscape)
        {
            var trigger = false;
            if (e.IsKeyDown)
            {
                trigger = _escapeDetector.OnKeyDown(e.VirtualKey, e.TimestampMs);
            }
            else if (e.IsKeyUp)
            {
                _escapeDetector.OnKeyUp(e.VirtualKey);
            }

            if (trigger)
            {
                Post(EmergencyStopRequested);
            }

            return false;
        }

        if (!_pttHeld && e.IsKeyDown && e.VirtualKey == _pttGesture.VirtualKey && ModifiersMatch(_pttGesture))
        {
            _pttHeld = true;
            Post(PushToTalkPressed);
            return true; // swallow so Alt+Space does not open the system menu or type a space
        }

        return false;
    }

    private static bool ModifiersMatch(HotkeyGesture gesture) =>
        gesture.Matches(ReadModifiers(), gesture.VirtualKey);

    private static HotkeyModifiers ReadModifiers()
    {
        var current = HotkeyModifiers.None;

        if ((NativeMethods.GetAsyncKeyState(VkControl) & 0x8000) != 0 ||
            (NativeMethods.GetAsyncKeyState(VkLControl) & 0x8000) != 0 ||
            (NativeMethods.GetAsyncKeyState(VkRControl) & 0x8000) != 0)
        {
            current |= HotkeyModifiers.Control;
        }

        if ((NativeMethods.GetAsyncKeyState(VkShift) & 0x8000) != 0 ||
            (NativeMethods.GetAsyncKeyState(VkLShift) & 0x8000) != 0 ||
            (NativeMethods.GetAsyncKeyState(VkRShift) & 0x8000) != 0)
        {
            current |= HotkeyModifiers.Shift;
        }

        if ((NativeMethods.GetAsyncKeyState(VkMenu) & 0x8000) != 0 ||
            (NativeMethods.GetAsyncKeyState(VkLMenu) & 0x8000) != 0 ||
            (NativeMethods.GetAsyncKeyState(VkRMenu) & 0x8000) != 0)
        {
            current |= HotkeyModifiers.Alt;
        }

        if ((NativeMethods.GetAsyncKeyState(VkLWin) & 0x8000) != 0 ||
            (NativeMethods.GetAsyncKeyState(VkRWin) & 0x8000) != 0)
        {
            current |= HotkeyModifiers.Windows;
        }

        return current;
    }

    private void OnGlobalHotkeyPressed()
    {
        if (!_disposed)
        {
            Post(CommandPaletteRequested);
        }
    }

    private void Post(Action? action)
    {
        if (action is null || _disposed) return;

        _dispatcher.BeginInvoke(DispatcherPriority.Input, action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        CommandPaletteRequested = null;
        PushToTalkPressed = null;
        PushToTalkReleased = null;
        EmergencyStopRequested = null;

        _commandHotkeys.Pressed -= OnGlobalHotkeyPressed;
        _commandHotkeys.Dispose();
        _hook.Dispose();
    }
}
