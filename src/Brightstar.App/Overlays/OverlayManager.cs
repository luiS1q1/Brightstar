using System.Windows.Threading;
using Brightstar.Core.Configuration;
using Brightstar.Core.Models;
using Brightstar.Core.Overlay;

namespace Brightstar.App.Overlays;

/// <summary>Owns the top pill and cursor overlay and enforces the auto-hide timer for text.</summary>
internal sealed class OverlayManager : IOverlayService, IDisposable
{
    private readonly TopPillWindow _topPill;
    private readonly AgentCursorWindow _cursorWindow;
    private readonly DispatcherTimer _textHideTimer;
    private int _textDurationMs;
    private bool _disposed;

    public AgentVisualState CurrentState => _topPill.CurrentState;

    public ICursorOverlay Cursor { get; }

    public OverlayManager(IAudioLevelSource audio, int textDurationMs = BrightstarConfig.DefaultTextDisplayDurationMs)
    {
        ArgumentNullException.ThrowIfNull(audio);

        _textDurationMs = Math.Clamp(textDurationMs, 3000, 4000);
        _topPill = new TopPillWindow(audio);
        _cursorWindow = new AgentCursorWindow();
        Cursor = _cursorWindow;

        _textHideTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            IsEnabled = false
        };
        _textHideTimer.Tick += OnTextHideTimerTick;
    }

    public int TextDurationMs
    {
        get => _textDurationMs;
        set => _textDurationMs = Math.Clamp(value, 3000, 4000);
    }

    public void SetState(AgentVisualState state)
    {
        if (state == AgentVisualState.Text)
        {
            return;
        }

        _textHideTimer.Stop();
        _topPill.ShowState(state);
    }

    public void ShowText(string text)
    {
        ShowText(text, TimeSpan.FromMilliseconds(_textDurationMs));
    }

    public void ShowText(string text, TimeSpan duration)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            HideTop();
            return;
        }

        _textHideTimer.Stop();
        var clampedMs = Math.Clamp(duration.TotalMilliseconds, 3000d, 4000d);
        _topPill.ShowTextPill(text);
        _textHideTimer.Interval = TimeSpan.FromMilliseconds(clampedMs);
        _textHideTimer.Start();
    }

    public void HideTop()
    {
        _textHideTimer.Stop();
        _topPill.ShowState(AgentVisualState.Hidden);
    }

    public void HideAll()
    {
        _textHideTimer.Stop();
        _topPill.HideImmediately();
        _cursorWindow.HideImmediately();
    }

    private void OnTextHideTimerTick(object? sender, EventArgs e)
    {
        _textHideTimer.Stop();
        _topPill.ShowState(AgentVisualState.Hidden);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _textHideTimer.Stop();
        _textHideTimer.Tick -= OnTextHideTimerTick;

        _topPill.HideImmediately();
        _cursorWindow.HideImmediately();
        if (_topPill.IsLoaded) _topPill.Close();
        if (_cursorWindow.IsLoaded) _cursorWindow.Close();
    }
}
