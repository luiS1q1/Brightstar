using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Brightstar.App.Overlays;
using Brightstar.Core.Configuration;
using Brightstar.Core.Interop;

namespace Brightstar.App.Windows;

/// <summary>Minimal monochrome settings dialog: API key and the two global hotkeys.</summary>
public partial class SettingsWindow : Window
{
    private readonly BrightstarConfig _baseConfig;
    private bool _repositionQueued;

    public event Action<BrightstarConfig>? Saved;

    public SettingsWindow(BrightstarConfig config, bool environmentKeySet, string? hotkeyWarning = null)
    {
        ArgumentNullException.ThrowIfNull(config);

        InitializeComponent();

        _baseConfig = config.Clone();
        ApiKeyBox.Password = config.GeminiApiKey ?? string.Empty;
        CommandHotkeyBox.Text = config.CommandHotkey;
        PttHotkeyBox.Text = config.PushToTalkHotkey;
        EnvHint.Text = environmentKeySet
            ? "GEMINI_API_KEY ist in der Umgebung gesetzt und aktiv."
            : "GEMINI_API_KEY ist in der Umgebung nicht gesetzt.";

        if (!string.IsNullOrWhiteSpace(hotkeyWarning))
        {
            ErrorText.Text = hotkeyWarning;
        }

        SourceInitialized += (_, _) =>
        {
            var hwnd = WindowPlacement.GetHandle(this);
            WindowPlacement.MakeToolWindow(hwnd);
            Reposition();
        };
        DpiChanged += (_, _) => QueueReposition();
    }

    private void Reposition()
    {
        var hwnd = WindowPlacement.GetHandle(this);
        if (hwnd == IntPtr.Zero) return;

        WindowPlacement.CenterOnMonitor(
            hwnd,
            MonitorService.GetActiveMonitor(),
            Width,
            Height,
            topmost: false,
            noActivate: false);
    }

    private void QueueReposition()
    {
        if (_repositionQueued) return;
        _repositionQueued = true;

        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            _repositionQueued = false;
            if (IsVisible) Reposition();
        }));
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // The mouse button was released during the drag.
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!HotkeyGesture.TryParse(CommandHotkeyBox.Text, out var commandGesture))
        {
            ErrorText.Text = "Ungültiger Hotkey für die Befehlszeile. Beispiel: Ctrl+Shift+Space";
            CommandHotkeyBox.Focus();
            return;
        }

        if (!HotkeyGesture.TryParse(PttHotkeyBox.Text, out var pttGesture))
        {
            ErrorText.Text = "Ungültiger Push-to-Talk-Hotkey. Beispiel: Alt+Space";
            PttHotkeyBox.Focus();
            return;
        }

        if (commandGesture == pttGesture)
        {
            ErrorText.Text = "Befehlszeile und Push-to-Talk dürfen nicht denselben Hotkey verwenden.";
            return;
        }

        var updated = _baseConfig.Clone();
        updated.GeminiApiKey = string.IsNullOrWhiteSpace(ApiKeyBox.Password) ? null : ApiKeyBox.Password.Trim();
        updated.CommandHotkey = commandGesture.ToString();
        updated.PushToTalkHotkey = pttGesture.ToString();

        ErrorText.Text = string.Empty;
        Saved?.Invoke(updated);
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
