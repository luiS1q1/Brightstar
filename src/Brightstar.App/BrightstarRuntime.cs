using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Brightstar.App.Overlays;
using Brightstar.App.Services;
using Brightstar.App.Windows;
using Brightstar.Core.Actions;
using Brightstar.Core.Audio;
using Brightstar.Core.Automation;
using Brightstar.Core.Capture;
using Brightstar.Core.Click;
using Brightstar.Core.Configuration;
using Brightstar.Core.Diagnostics;
using Brightstar.Core.Input;
using Brightstar.Core.Interop;
using Brightstar.Core.Models;
using Brightstar.Core.Providers.Gemini;

namespace Brightstar.App;

/// <summary>
/// Central orchestration: configuration, tray, hotkeys, overlays, preview and dry-run.
/// In idle it keeps zero windows visible; only the tray icon remains.
/// </summary>
internal sealed class BrightstarRuntime : IDisposable
{
    private const string PlannerSystemPrompt = """
        Du bist Brightstar, ein präziser Desktop-Agent für Windows.
        Übersetze den Befehl des Nutzers in 1 bis 3 konkrete Aktionen im Brightstar-Action-Schema.
        Antworte ausschließlich mit JSON: {"actions":[...]}.
        Erlaubte Aktionen (jeweils ein Objekt mit genau einem Schlüssel):
        - {"click_id":{"id":3,"label":"optional"}}
        - {"click_target":{"description":"kurze Beschreibung","x":500,"y":500}} (x/y optional, 0..1000)
        - {"double_click":{"id":3}} oder {"double_click":{"description":"..."}}
        - {"right_click":{"id":3}} oder {"right_click":{"description":"..."}}
        - {"type_text":{"text":"...","submit":true}}
        - {"hotkey":{"keys":"Ctrl+L"}}
        - {"scroll":{"direction":"down","amount":3}}
        - {"wait":{"ms":300}}
        - {"say":{"text":"kurzer deutscher Status"}}
        - {"done":{"summary":"kurze deutsche Zusammenfassung"}}
        Regeln:
        - Bevorzuge click_id, wenn das Ziel eindeutig in der UIA-Liste steht.
        - Sonst click_target mit einer klaren Beschreibung.
        - Maximal 3 Aktionen. Beende den Plan mit done.
        - Nutze niemals Passwortfelder.
        """;

    private readonly Dispatcher _dispatcher;
    private readonly ConfigStore _configStore = new();
    private BrightstarConfig _config;

    private readonly MockAudioLevelSource _audio = new();
    private readonly OverlayManager _overlays;
    private readonly DxgiScreenCaptureService _capture;
    private readonly UiAutomationService _uia = new();
    private readonly InputEngine _input = new();
    private readonly MockModelProvider _model = new();
    private readonly MockSpeechToTextService _stt = new();

    private readonly CommandPaletteWindow _palette;
    private readonly HotkeyCoordinator _hotkeys;
    private readonly TrayIconService _tray;

    private CancellationTokenSource? _operationCts;
    private SettingsWindow? _settingsWindow;
    private bool _pttActive;
    private bool _disposed;
    private bool _dryRunMode;
    private string? _hotkeyWarning;

    public event Action? ExitRequested;

    public BrightstarRuntime(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        _config = _configStore.Load();
        if (!string.IsNullOrEmpty(_configStore.LastError))
        {
            AppLog.Warn(_configStore.LastError);
        }

        _overlays = new OverlayManager(_audio, _config.TextDisplayDurationMs);
        _capture = new DxgiScreenCaptureService(_config.MaxCaptureEdge, _config.JpegQuality);

        _palette = new CommandPaletteWindow();
        _palette.CommandSubmitted += OnCommandSubmitted;

        var commandGesture = ParseHotkeyOrDefault(_config.CommandHotkey, BrightstarConfig.DefaultCommandHotkey);
        var pttGesture = ParseHotkeyOrDefault(_config.PushToTalkHotkey, BrightstarConfig.DefaultPushToTalkHotkey);

        _hotkeys = new HotkeyCoordinator(dispatcher, commandGesture, pttGesture);
        _hotkeys.CommandPaletteRequested += OnCommandPaletteRequested;
        _hotkeys.PushToTalkPressed += OnPushToTalkPressed;
        _hotkeys.PushToTalkReleased += OnPushToTalkReleased;
        _hotkeys.EmergencyStopRequested += OnEmergencyStopRequested;

        _tray = new TrayIconService();
        _tray.PreviewRequested += () => _ = RunUiPreviewAsync();
        _tray.DryRunRequested += () => _ = RunDryRunAsync();
        _tray.SettingsRequested += ShowSettings;
        _tray.ExitRequested += () => ExitRequested?.Invoke();
    }

    public void Start(StartupOptions options)
    {
        _dryRunMode = options.DryRun;
        var apiKey = _configStore.ResolveGeminiApiKey(_config);
        var keySource = apiKey is null
            ? "nicht gesetzt"
            : ConfigStore.IsGeminiApiKeySetInEnvironment()
                ? ConfigStore.GeminiApiKeyEnvironmentVariable
                : "config.json";

        if (!string.IsNullOrEmpty(_hotkeys.CommandHotkeyError))
        {
            _hotkeyWarning = $"Befehlshotkey konnte nicht registriert werden: {_hotkeys.CommandHotkeyError}";
            AppLog.Warn(_hotkeyWarning);
        }

        AppLog.Info(
            $"Brightstar gestartet. Config={_configStore.ConfigPath}; API-Key={keySource}; " +
            $"Befehl={_hotkeys.CommandGesture}; PTT={_hotkeys.PttGesture}; " +
            $"Tray={(options.DryRun ? "Dry-Run" : options.UiPreview ? "UI-Vorschau" : options.Settings ? "Einstellungen" : "Leerlauf")}.");

        // Command-line modes. Normal startup shows no window at all.
        if (options.UiPreview)
        {
            _ = RunUiPreviewAsync(options.ExitAfterAction);
        }
        else if (options.DryRun)
        {
            _ = RunDryRunAsync(options.ExitAfterAction);
        }
        else if (options.Settings)
        {
            ShowSettings(options.ExitAfterAction);
        }
    }

    // ---------------------------------------------------------------------
    // Hotkeys, palette, settings, emergency stop
    // ---------------------------------------------------------------------

    private void OnCommandPaletteRequested()
    {
        if (_disposed) return;
        _palette.Toggle();
    }

    private void OnCommandSubmitted(string text)
    {
        if (_disposed) return;

        CancelOperationAndDetach();
        _pttActive = false;
        AppLog.Info($"Befehl empfangen: {ShortenForLog(text, 180)}");

        var apiKey = _configStore.ResolveGeminiApiKey(_config);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _overlays.ShowText("Kein Gemini API-Key gesetzt. Bitte in den Einstellungen hinterlegen.");
            return;
        }

        _ = RunCommandAsync(text, apiKey);
    }

    // ---------------------------------------------------------------------
    // Milestone 2: command → plan → 3-stage click execution
    // ---------------------------------------------------------------------

    private async Task RunCommandAsync(string command, string apiKey)
    {
        var cts = BeginOperation();
        var ct = cts.Token;
        var config = _config.Clone();

        try
        {
            _overlays.SetState(AgentVisualState.Working);

            // Let the command palette hide and the previous foreground window settle.
            await Task.Delay(120, ct);

            using var gemini = new GeminiApiClient(apiKey);
            var planner = new GeminiSingleStepPlanner(gemini, config.FastModel);
            var grounder = new GeminiGrounderProvider(gemini, config.GrounderModel);
            var decision = new GeminiDecisionProvider(gemini, config.DecisionModel);

            var frame = await _capture.CaptureActiveMonitorAsync(ct);
            var elements = await _uia.GetForegroundElementsAsync(ct);
            ct.ThrowIfCancellationRequested();

            var request = new ModelRequest(
                PlannerSystemPrompt,
                command,
                [new ModelImage(frame.JpegBytes, frame.ContentType, frame.ImageWidth, frame.ImageHeight)],
                elements);

            var response = await planner.GenerateAsync(request, ct);
            ct.ThrowIfCancellationRequested();

            var actions = ActionParser.Parse(response.Text);
            if (actions.Count > GeminiSingleStepPlanner.MaxActions)
            {
                actions = actions.Take(GeminiSingleStepPlanner.MaxActions).ToList();
            }

            var options = new ClickEngineOptions
            {
                DryRun = _dryRunMode,
                VerifyVisualClicks = config.VerifyVisualClicks,
                DebugClickLog = config.DebugClickLog
            };
            var debugLog = config.DebugClickLog ? new ClickDebugLog() : null;
            var clickEngine = new ClickEngine(_capture, _uia, _input, _overlays, grounder, decision, options, debugLog);
            var executor = new ActionExecutor(_input, _overlays, clickEngine, options);

            var result = await executor.ExecuteAsync(actions, elements, ct);
            if (!IsCurrent(cts))
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(result.FinalMessage))
            {
                _overlays.ShowText(result.FinalMessage);
            }
            else
            {
                _overlays.HideAll();
            }

            AppLog.Info(
                $"Befehl ausgeführt: {result.ExecutedActions} Aktion(en), Erfolg={result.Success}" +
                (result.FinalMessage is null ? "." : $", Meldung=\"{ShortenForLog(result.FinalMessage, 120)}\"."));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Cancelled by emergency stop, push-to-talk or a newer command.
        }
        catch (OperationCanceledException)
        {
            if (IsCurrent(cts))
            {
                _overlays.ShowText("Zeitüberschreitung bei der Gemini-Anfrage.");
            }
        }
        catch (GeminiRateLimitException)
        {
            AppLog.Warn("Gemini-API-Limit erreicht (HTTP 429).");
            if (IsCurrent(cts))
            {
                _overlays.ShowText("API-Limit erreicht.");
            }
        }
        catch (GeminiApiException ex)
        {
            AppLog.Warn($"Gemini-API-Fehler: HTTP {ex.StatusCode}: {ShortenForLog(ex.Message, 200)}");
            if (IsCurrent(cts))
            {
                _overlays.ShowText($"Gemini-Fehler (HTTP {ex.StatusCode}).");
            }
        }
        catch (GeminiResponseException ex)
        {
            AppLog.Warn($"Ungültige Gemini-Antwort: {ex.Message}");
            if (IsCurrent(cts))
            {
                _overlays.ShowText("Ungültige Antwort vom Modell.");
            }
        }
        catch (HttpRequestException ex)
        {
            AppLog.Warn($"Gemini nicht erreichbar: {ex.Message}");
            if (IsCurrent(cts))
            {
                _overlays.ShowText("Keine Verbindung zur Gemini-API.");
            }
        }
        catch (ActionParseException ex)
        {
            AppLog.Warn($"Aktionsplan ungültig: {ex.Message}");
            if (IsCurrent(cts))
            {
                _overlays.ShowText("Aktion konnte nicht gelesen werden.");
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Befehl fehlgeschlagen", ex);
            if (IsCurrent(cts))
            {
                _overlays.ShowText("Befehl fehlgeschlagen. Details im Log.");
            }
        }
        finally
        {
            var wasCurrent = IsCurrent(cts);
            EndOperation(cts);
            if (wasCurrent)
            {
                _overlays.Cursor.Hide();
            }
        }
    }

    private void OnPushToTalkPressed()
    {
        if (_disposed || _pttActive) return;

        CancelOperationAndDetach();
        _pttActive = true;
        _overlays.SetState(AgentVisualState.Listening);
        AppLog.Info("Push-to-Talk gedrückt (Mock-Amplitude).");
    }

    private void OnPushToTalkReleased()
    {
        if (_disposed || !_pttActive) return;

        _pttActive = false;
        _overlays.SetState(AgentVisualState.Hidden);
        AppLog.Info("Push-to-Talk losgelassen.");
    }

    private void OnEmergencyStopRequested()
    {
        if (_disposed) return;
        EmergencyStop("Esc×2");
    }

    private void EmergencyStop(string reason)
    {
        AppLog.Info($"Not-Aus ausgelöst ({reason}).");
        _pttActive = false;
        CancelOperationAndDetach();

        try
        {
            _input.ReleaseAll();
        }
        catch (Exception ex)
        {
            AppLog.Error("ReleaseAll im Not-Aus fehlgeschlagen", ex);
        }

        _palette.HidePalette();
        _overlays.HideAll();
    }

    private void ShowSettings() => ShowSettings(exitAfterClose: false);

    private void ShowSettings(bool exitAfterClose)
    {
        if (_disposed) return;

        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        var window = new SettingsWindow(
            _config,
            ConfigStore.IsGeminiApiKeySetInEnvironment(),
            _hotkeyWarning);

        _settingsWindow = window;
        window.Saved += OnSettingsSaved;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_settingsWindow, window))
            {
                _settingsWindow = null;
            }

            if (exitAfterClose && !_disposed)
            {
                _ = _dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_disposed)
                    {
                        ExitRequested?.Invoke();
                    }
                }));
            }
        };

        window.Show();
        window.Activate();
        var hwnd = WindowPlacement.GetHandle(window);
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.SetForegroundWindow(hwnd);
        }

        window.Focus();
    }

    private void OnSettingsSaved(BrightstarConfig updated)
    {
        if (_disposed) return;

        var saved = updated.Clone();

        try
        {
            _configStore.Save(saved);
        }
        catch (Exception ex)
        {
            AppLog.Error("Einstellungen konnten nicht gespeichert werden", ex);
            _overlays.ShowText("Einstellungen konnten nicht gespeichert werden. Details im Log.");
            return;
        }

        if (!HotkeyGesture.TryParse(saved.CommandHotkey, out var commandGesture) ||
            !HotkeyGesture.TryParse(saved.PushToTalkHotkey, out var pttGesture))
        {
            _overlays.ShowText("Ungültige Hotkey-Konfiguration. Bitte erneut prüfen.");
            return;
        }

        if (!_hotkeys.ApplyHotkeys(commandGesture, pttGesture, out var error))
        {
            // Keep the previous hotkeys but preserve the new API key setting.
            saved.CommandHotkey = _config.CommandHotkey;
            saved.PushToTalkHotkey = _config.PushToTalkHotkey;

            try
            {
                _configStore.Save(saved);
            }
            catch (Exception ex)
            {
                AppLog.Error("Konfiguration konnte nach Hotkey-Fehler nicht zurückgeschrieben werden", ex);
            }

            _hotkeyWarning = $"Hotkey konnte nicht registriert werden: {error}";
            AppLog.Warn(_hotkeyWarning);
            _config = saved.Clone();
            _overlays.ShowText("Hotkey nicht verfügbar. Der bisherige Hotkey bleibt aktiv.");
            return;
        }

        _hotkeyWarning = null;
        _config = saved.Clone();
        _overlays.TextDurationMs = _config.TextDisplayDurationMs;
        _overlays.ShowText("Einstellungen gespeichert.");
        AppLog.Info("Einstellungen gespeichert und Hotkeys aktualisiert.");
    }

    // ---------------------------------------------------------------------
    // UI preview (hidden → active → idle → working → text + custom cursor)
    // ---------------------------------------------------------------------

    public Task RunUiPreviewAsync() => RunUiPreviewAsync(exitAfterAction: false);

    private async Task RunUiPreviewAsync(bool exitAfterAction)
    {
        if (_disposed) return;

        var cts = BeginOperation();
        var ct = cts.Token;
        _pttActive = false;

        try
        {
            _overlays.HideAll();
            AppLog.Info("UI-Vorschau gestartet.");
            await Task.Delay(420, ct);

            // 1) active with mock amplitude
            _overlays.SetState(AgentVisualState.Active);
            AppLog.Info("UI-Vorschau: hidden → active (Mock-Amplitude).");
            await Task.Delay(950, ct);

            // 2) custom cursor with mini LED pill, two glide + click pulses (no real input)
            var monitor = MonitorService.GetActiveMonitor();
            var work = monitor.WorkArea;
            var start = MonitorService.GetCursorPosition();
            var target1 = new ScreenPoint(
                work.X + (int)Math.Round(work.Width * 0.50d),
                work.Y + (int)Math.Round(work.Height * 0.46d));
            var target2 = new ScreenPoint(
                work.X + (int)Math.Round(work.Width * 0.61d),
                work.Y + (int)Math.Round(work.Height * 0.57d));

            await _overlays.Cursor.ShowAsync(start, target1, "Klicke…", TimeSpan.FromMilliseconds(160), ct);
            await Task.Delay(130, ct);
            await _overlays.Cursor.PulseClickAsync(ct);
            await Task.Delay(150, ct);
            await _overlays.Cursor.MoveToAsync(target2, null, TimeSpan.FromMilliseconds(150), ct);
            await Task.Delay(130, ct);
            await _overlays.Cursor.PulseClickAsync(ct);
            await Task.Delay(170, ct);
            _overlays.Cursor.Hide();
            await Task.Delay(210, ct);
            await Task.Delay(900, ct);

            // 3) idle: calm breathing center line
            _overlays.SetState(AgentVisualState.Idle);
            AppLog.Info("UI-Vorschau: idle.");
            await Task.Delay(2200, ct);

            // 4) working: slightly more alert center line
            _overlays.SetState(AgentVisualState.Working);
            AppLog.Info("UI-Vorschau: working.");
            await Task.Delay(1300, ct);

            // 5) text: morph to a two-line text pill and auto-hide after 3.6 s
            _overlays.ShowText("Alles erledigt. Der Bericht wurde gespeichert und liegt im richtigen Ordner.");
            AppLog.Info("UI-Vorschau: text (Auto-Hide 3,6 s).");
            await Task.Delay(4300, ct);

            AppLog.Info("UI-Vorschau abgeschlossen: hidden.");
        }
        catch (OperationCanceledException)
        {
            // Cancelled by PTT, emergency stop or a newer operation.
        }
        catch (Exception ex)
        {
            AppLog.Error("UI-Vorschau fehlgeschlagen", ex);
            if (IsCurrent(cts))
            {
                _overlays.ShowText("UI-Vorschau fehlgeschlagen. Details stehen im Log.");
            }
        }
        finally
        {
            var wasCurrent = IsCurrent(cts);
            EndOperation(cts);
            if (wasCurrent && exitAfterAction)
            {
                _ = _dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_disposed)
                    {
                        ExitRequested?.Invoke();
                    }
                }));
            }
        }
    }

    // ---------------------------------------------------------------------
    // Dry-run: real capture + real UIA + mock model/STT, no real input
    // ---------------------------------------------------------------------

    public Task RunDryRunAsync() => RunDryRunAsync(exitAfterAction: false);

    private async Task RunDryRunAsync(bool exitAfterAction)
    {
        if (_disposed) return;

        var cts = BeginOperation();
        var ct = cts.Token;
        _pttActive = false;

        try
        {
            // Hide overlays first so the capture shows only the user's desktop.
            _overlays.HideAll();
            await Task.Delay(280, ct);

            var report = new StringBuilder();
            report.AppendLine("Brightstar Dry-Run");
            report.AppendLine($"Zeit: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
            report.AppendLine($"Konfiguration: {_configStore.ConfigPath}");

            var apiKey = _configStore.ResolveGeminiApiKey(_config);
            var keySource = apiKey is null
                ? "nicht gesetzt"
                : ConfigStore.IsGeminiApiKeySetInEnvironment()
                    ? ConfigStore.GeminiApiKeyEnvironmentVariable
                    : "config.json";
            report.AppendLine($"API-Key: {keySource}");
            report.AppendLine($"Hotkeys: Befehlszeile={_hotkeys.CommandGesture} (registriert={string.IsNullOrEmpty(_hotkeys.CommandHotkeyError)}), Push-to-Talk={_hotkeys.PttGesture}");
            report.AppendLine("Modus: Dry-Run – es wird kein echter Maus- oder Tastatur-Input gesendet.");
            report.AppendLine();

            var monitor = MonitorService.GetActiveMonitor();
            report.AppendLine(
                $"Aktiver Monitor: {monitor.DeviceName} @ ({monitor.Bounds.X},{monitor.Bounds.Y}) " +
                $"{monitor.Bounds.Width}×{monitor.Bounds.Height}px, DPI {monitor.Dpi} ({monitor.ScaleFactor:0.##}×), " +
                $"WorkArea {monitor.WorkArea.Width}×{monitor.WorkArea.Height}px");

            var frame = await _capture.CaptureActiveMonitorAsync(ct);
            ct.ThrowIfCancellationRequested();

            report.AppendLine(
                $"Capture: {frame.Backend}, {frame.SourceWidth}×{frame.SourceHeight} → " +
                $"{frame.ImageWidth}×{frame.ImageHeight} JPEG, {frame.JpegBytes.Length} Bytes, {frame.CaptureMilliseconds:0.0} ms");

            var p00 = CoordinateMapper.NormalizedToPhysical(0, 0, frame.MonitorBounds);
            var p500 = CoordinateMapper.NormalizedToPhysical(500, 500, frame.MonitorBounds);
            var p1000 = CoordinateMapper.NormalizedToPhysical(1000, 1000, frame.MonitorBounds);
            report.AppendLine($"Normiert→Physisch: (0,0)→({p00.X},{p00.Y}); (500,500)→({p500.X},{p500.Y}); (1000,1000)→({p1000.X},{p1000.Y})");

            var elements = await _uia.GetForegroundElementsAsync(ct);
            ct.ThrowIfCancellationRequested();
            report.AppendLine($"UI Automation: {elements.Count} sichtbare interaktive Elemente (Passwortfelder ausgeschlossen)");
            foreach (var element in elements.Take(30))
            {
                report.AppendLine("  " + element.ToPromptLine());
            }
            report.AppendLine();

            _overlays.SetState(AgentVisualState.Working);

            var modelTask = _model.GenerateAsync(
                new ModelRequest(
                    "Du bist Brightstar.",
                    "Dry-Run: Beschreibe den Screenshot kurz.",
                    [new ModelImage(frame.JpegBytes, frame.ContentType, frame.ImageWidth, frame.ImageHeight)],
                    elements),
                ct);
            var sttTask = _stt.TranscribeAsync(new byte[3200], 16000, "de", ct);

            var modelResponse = await modelTask;
            var transcription = await sttTask;
            ct.ThrowIfCancellationRequested();

            report.AppendLine($"Modell (Mock): {modelResponse.Text}");
            report.AppendLine($"STT (Mock): \"{transcription.Text}\" ({_stt.ProviderName}, {transcription.Language})");

            var logDirectory = AppLog.LogDirectory;
            Directory.CreateDirectory(logDirectory);
            var capturePath = Path.Combine(logDirectory, "dry-run-capture.jpg");
            var reportPath = Path.Combine(logDirectory, "dry-run.log");

            await File.WriteAllBytesAsync(capturePath, frame.JpegBytes, ct);
            report.AppendLine($"Capture-Datei: {capturePath}");
            await File.WriteAllTextAsync(reportPath, report.ToString(), ct);

            AppLog.Info(
                $"Dry-Run abgeschlossen: {frame.Backend}, {frame.ImageWidth}×{frame.ImageHeight}, " +
                $"{elements.Count} UIA-Elemente, {frame.CaptureMilliseconds:0.0} ms. Report: {reportPath}");

            _overlays.ShowText(
                $"Dry-Run ok: {frame.ImageWidth}×{frame.ImageHeight}, {elements.Count} Elemente, " +
                $"{frame.CaptureMilliseconds:0} ms ({frame.Backend}).");
            await Task.Delay(3900, ct);
        }
        catch (OperationCanceledException)
        {
            AppLog.Info("Dry-Run abgebrochen.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Dry-Run fehlgeschlagen", ex);
            try
            {
                Directory.CreateDirectory(AppLog.LogDirectory);
                var reportPath = Path.Combine(AppLog.LogDirectory, "dry-run.log");
                await File.AppendAllTextAsync(
                    reportPath,
                    $"{Environment.NewLine}Dry-Run fehlgeschlagen: {ex.GetType().Name}: {ex.Message}{Environment.NewLine}");
            }
            catch
            {
                // Logging errors in the error path are ignored.
            }

            if (IsCurrent(cts))
            {
                _overlays.ShowText("Dry-Run fehlgeschlagen. Details stehen im Log.");
            }
        }
        finally
        {
            var wasCurrent = IsCurrent(cts);
            EndOperation(cts);
            if (wasCurrent && exitAfterAction)
            {
                _ = _dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_disposed)
                    {
                        ExitRequested?.Invoke();
                    }
                }));
            }
        }
    }

    // ---------------------------------------------------------------------
    // Operation cancellation helpers
    // ---------------------------------------------------------------------

    private CancellationTokenSource BeginOperation()
    {
        var old = _operationCts;
        _operationCts = null;
        old?.Cancel();

        var cts = new CancellationTokenSource();
        _operationCts = cts;
        return cts;
    }

    private void CancelOperationAndDetach()
    {
        var old = _operationCts;
        _operationCts = null;
        old?.Cancel();
    }

    private bool IsCurrent(CancellationTokenSource cts) =>
        !_disposed && ReferenceEquals(_operationCts, cts);

    private void EndOperation(CancellationTokenSource cts)
    {
        if (ReferenceEquals(_operationCts, cts))
        {
            _operationCts = null;
        }

        cts.Dispose();
    }

    private static HotkeyGesture ParseHotkeyOrDefault(string? text, string fallback)
    {
        if (HotkeyGesture.TryParse(text, out var gesture))
        {
            return gesture;
        }

        if (HotkeyGesture.TryParse(fallback, out var fallbackGesture))
        {
            return fallbackGesture;
        }

        throw new InvalidOperationException("Standard-Hotkey ist ungültig.");
    }

    private static string ShortenForLog(string text, int maxLength)
    {
        var singleLine = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length <= maxLength ? singleLine : singleLine[..maxLength] + "…";
    }

    // ---------------------------------------------------------------------
    // Dispose / shutdown
    // ---------------------------------------------------------------------

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        CancelOperationAndDetach();

        try
        {
            _input.ReleaseAll();
        }
        catch (Exception ex)
        {
            AppLog.Error("ReleaseAll beim Beenden fehlgeschlagen", ex);
        }

        try
        {
            _hotkeys.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Error("Hotkeys konnten nicht sauber freigegeben werden", ex);
        }

        try
        {
            _palette.CommandSubmitted -= OnCommandSubmitted;
            _palette.ForceClose();
        }
        catch (Exception ex)
        {
            AppLog.Error("Befehlszeile konnte nicht geschlossen werden", ex);
        }

        if (_settingsWindow is not null)
        {
            try
            {
                _settingsWindow.Saved -= OnSettingsSaved;
                if (_settingsWindow.IsLoaded) _settingsWindow.Close();
            }
            catch (Exception ex)
            {
                AppLog.Error("Einstellungen konnten nicht geschlossen werden", ex);
            }

            _settingsWindow = null;
        }

        try
        {
            _overlays.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Error("Overlays konnten nicht sauber freigegeben werden", ex);
        }

        try
        {
            _tray.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Error("Tray-Icon konnte nicht sauber entfernt werden", ex);
        }

        try
        {
            _capture.Dispose();
        }
        catch (Exception ex)
        {
            AppLog.Error("Capture-Ressourcen konnten nicht sauber freigegeben werden", ex);
        }

        AppLog.Info("Brightstar beendet.");
    }
}
