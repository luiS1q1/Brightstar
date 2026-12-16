namespace Brightstar.Core.Input;

public enum HeldMouseButton
{
    Left,
    Right,
    Middle
}

/// <summary>Tracks synthetic keys and mouse buttons currently held down by the agent.</summary>
public sealed class HeldInputTracker
{
    private readonly object _gate = new();
    private readonly HashSet<int> _keys = new();
    private readonly HashSet<HeldMouseButton> _buttons = new();

    public bool HasAny
    {
        get
        {
            lock (_gate)
            {
                return _keys.Count > 0 || _buttons.Count > 0;
            }
        }
    }

    public void PressKey(int virtualKey)
    {
        lock (_gate)
        {
            _keys.Add(virtualKey);
        }
    }

    public void ReleaseKey(int virtualKey)
    {
        lock (_gate)
        {
            _keys.Remove(virtualKey);
        }
    }

    public void PressMouse(HeldMouseButton button)
    {
        lock (_gate)
        {
            _buttons.Add(button);
        }
    }

    public void ReleaseMouse(HeldMouseButton button)
    {
        lock (_gate)
        {
            _buttons.Remove(button);
        }
    }

    public (int[] Keys, HeldMouseButton[] Buttons) Snapshot()
    {
        lock (_gate)
        {
            return (_keys.ToArray(), _buttons.ToArray());
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _keys.Clear();
            _buttons.Clear();
        }
    }
}
