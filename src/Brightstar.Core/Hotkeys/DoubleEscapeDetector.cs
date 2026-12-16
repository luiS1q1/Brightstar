namespace Brightstar.Core.Hotkeys;

/// <summary>
/// Detects two discrete Esc key presses within 600 ms. Key auto-repeat is ignored:
/// Esc must be released between the two presses. Pure logic, fully unit-testable.
/// </summary>
public sealed class DoubleEscapeDetector
{
    public const int VirtualKeyEscape = 0x1B;
    public const long DefaultWindowMs = 600;

    private readonly long _windowMs;
    private bool _escapeIsDown;
    private long? _firstPressAtMs;

    public DoubleEscapeDetector(long windowMs = DefaultWindowMs)
    {
        if (windowMs <= 0) throw new ArgumentOutOfRangeException(nameof(windowMs));
        _windowMs = windowMs;
    }

    public long WindowMs => _windowMs;

    /// <summary>Call on every key-down. Returns true exactly when the second Esc press completes the emergency gesture.</summary>
    public bool OnKeyDown(int virtualKey, long timestampMs)
    {
        if (virtualKey != VirtualKeyEscape || _escapeIsDown)
        {
            return false;
        }

        _escapeIsDown = true;

        if (_firstPressAtMs is long first)
        {
            var elapsed = timestampMs - first;
            if (elapsed >= 0 && elapsed <= _windowMs)
            {
                _firstPressAtMs = null;
                return true;
            }
        }

        _firstPressAtMs = timestampMs;
        return false;
    }

    public void OnKeyUp(int virtualKey)
    {
        if (virtualKey == VirtualKeyEscape)
        {
            _escapeIsDown = false;
        }
    }

    public void Reset()
    {
        _escapeIsDown = false;
        _firstPressAtMs = null;
    }
}
