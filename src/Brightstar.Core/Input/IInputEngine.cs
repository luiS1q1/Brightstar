using Brightstar.Core.Configuration;
using Brightstar.Core.Models;

namespace Brightstar.Core.Input;

/// <summary>All synthetic mouse and keyboard input goes through this interface.</summary>
public interface IInputEngine
{
    /// <summary>Moves the mouse to a physical pixel with a tagged absolute move.</summary>
    Task MoveAsync(ScreenPoint point, CancellationToken cancellationToken = default);

    Task ClickAsync(ScreenPoint point, CancellationToken cancellationToken = default);

    Task DoubleClickAsync(ScreenPoint point, CancellationToken cancellationToken = default);

    Task RightClickAsync(ScreenPoint point, CancellationToken cancellationToken = default);

    /// <summary>Scrolls by wheel notches (positive = up/right, negative = down/left).</summary>
    Task ScrollAsync(ScreenPoint? point, int verticalNotches, int horizontalNotches = 0, CancellationToken cancellationToken = default);

    /// <summary>Presses a key combination such as Ctrl+S.</summary>
    Task HotkeyAsync(HotkeyGesture gesture, CancellationToken cancellationToken = default);

    /// <summary>Types arbitrary Unicode text (including äöüß€) with KEYEVENTF_UNICODE.</summary>
    Task TypeTextAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Releases every key and mouse button currently held by the agent. Never throws.</summary>
    void ReleaseAll();
}
