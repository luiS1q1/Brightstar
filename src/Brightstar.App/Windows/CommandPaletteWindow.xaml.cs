using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Brightstar.App.Overlays;
using Brightstar.Core.Diagnostics;
using Brightstar.Core.Interop;
using Brightstar.Core.Models;

namespace Brightstar.App.Windows;

/// <summary>
/// Borderless text command pill in the same monochrome look. Unlike the HUD overlays it takes
/// keyboard focus while open, because the user types a command into it.
/// </summary>
public partial class CommandPaletteWindow : Window
{
    private const double CanvasWidth = 620d;
    private const double CanvasHeight = 116d;
    private const double WindowTopOffset = 6d;

    private bool _allowClose;
    private bool _isPaletteOpen;
    private bool _repositionQueued;

    public event Action<string>? CommandSubmitted;

    public bool IsPaletteOpen => _isPaletteOpen;

    public CommandPaletteWindow()
    {
        InitializeComponent();

        SourceInitialized += (_, _) =>
        {
            WindowPlacement.MakeToolWindow(WindowPlacement.GetHandle(this));
        };
        Deactivated += (_, _) =>
        {
            if (_isPaletteOpen)
            {
                HidePalette();
            }
        };
        DpiChanged += (_, _) => QueueReposition();
        UpdatePlaceholder();
    }

    public void Toggle()
    {
        if (_isPaletteOpen)
        {
            HidePalette();
        }
        else
        {
            ShowPalette();
        }
    }

    public void ShowPalette()
    {
        var monitor = MonitorService.GetActiveMonitor();
        _isPaletteOpen = true;

        if (!IsVisible)
        {
            Show();
        }

        InputBox.Text = string.Empty;
        UpdatePlaceholder();
        Reposition(monitor);
        Activate();

        var hwnd = WindowPlacement.GetHandle(this);
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.SetForegroundWindow(hwnd);
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_isPaletteOpen) return;
            Activate();
            InputBox.Focus();
            Keyboard.Focus(InputBox);
            InputBox.CaretIndex = InputBox.Text.Length;
        }));
    }

    public void HidePalette()
    {
        if (!_isPaletteOpen && !IsVisible)
        {
            return;
        }

        _isPaletteOpen = false;
        InputBox.Text = string.Empty;
        UpdatePlaceholder();

        if (IsVisible)
        {
            Hide();
        }
    }

    public void ForceClose()
    {
        _isPaletteOpen = false;
        _allowClose = true;
        if (IsLoaded)
        {
            Close();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            HidePalette();
            return;
        }

        base.OnClosing(e);
    }

    private void Reposition(MonitorInfo monitor)
    {
        var hwnd = WindowPlacement.GetHandle(this);
        if (hwnd == IntPtr.Zero) return;

        WindowPlacement.PlaceTopCentered(
            hwnd,
            monitor,
            CanvasWidth,
            CanvasHeight,
            WindowTopOffset,
            topmost: true,
            noActivate: true);
    }

    private void QueueReposition()
    {
        if (_repositionQueued) return;
        _repositionQueued = true;

        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            _repositionQueued = false;
            if (IsVisible)
            {
                Reposition(MonitorService.GetActiveMonitor());
            }
        }));
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HidePalette();
        }
    }

    private void InputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HidePalette();
            return;
        }

        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        var text = InputBox.Text.Trim();
        HidePalette();

        if (text.Length == 0)
        {
            return;
        }

        AppLog.Info($"Befehlszeile abgeschickt ({text.Length} Zeichen).");
        CommandSubmitted?.Invoke(text);
    }

    private void InputBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        UpdatePlaceholder();
    }

    private void UpdatePlaceholder()
    {
        if (Placeholder is null || InputBox is null) return;
        Placeholder.Visibility = string.IsNullOrEmpty(InputBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }
}
