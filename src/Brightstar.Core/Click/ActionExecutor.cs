using System.Net.Http;
using Brightstar.Core.Actions;
using Brightstar.Core.Configuration;
using Brightstar.Core.Diagnostics;
using Brightstar.Core.Input;
using Brightstar.Core.Interop;
using Brightstar.Core.Models;
using Brightstar.Core.Overlay;
using Brightstar.Core.Providers.Gemini;

namespace Brightstar.Core.Click;

/// <summary>
/// Executes a parsed action plan sequentially. Click actions go through the 3-stage
/// <see cref="ClickEngine"/>; keyboard, scroll, wait, say and done are handled directly.
/// API and parse errors are converted into short German messages for the top pill.
/// </summary>
public sealed class ActionExecutor
{
    private readonly IInputEngine _input;
    private readonly IOverlayService _overlays;
    private readonly ClickEngine _clickEngine;
    private readonly ClickEngineOptions _options;

    public ActionExecutor(
        IInputEngine input,
        IOverlayService overlays,
        ClickEngine clickEngine,
        ClickEngineOptions? options = null)
    {
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _overlays = overlays ?? throw new ArgumentNullException(nameof(overlays));
        _clickEngine = clickEngine ?? throw new ArgumentNullException(nameof(clickEngine));
        _options = options ?? new ClickEngineOptions();
    }

    public async Task<ActionExecutionResult> ExecuteAsync(
        IReadOnlyList<AgentAction> actions,
        IReadOnlyList<UiElementInfo>? uiElements = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actions);
        cancellationToken.ThrowIfCancellationRequested();

        var executed = 0;
        try
        {
            foreach (var action in actions)
            {
                cancellationToken.ThrowIfCancellationRequested();

                switch (action)
                {
                    case ClickIdAction clickId:
                    {
                        var outcome = await _clickEngine.ClickAsync(
                            new ClickRequest(
                                clickId.Label ?? string.Empty,
                                ElementId: clickId.Id,
                                UiElements: uiElements),
                            cancellationToken).ConfigureAwait(true);

                        if (!outcome.Success)
                        {
                            return new ActionExecutionResult(false, outcome.Message ?? "Klick fehlgeschlagen.", executed);
                        }

                        break;
                    }

                    case ClickTargetAction clickTarget:
                    {
                        var outcome = await _clickEngine.ClickAsync(
                            new ClickRequest(
                                clickTarget.Description,
                                NormalizedX: clickTarget.X,
                                NormalizedY: clickTarget.Y,
                                UiElements: uiElements),
                            cancellationToken).ConfigureAwait(true);

                        if (!outcome.Success)
                        {
                            return new ActionExecutionResult(false, outcome.Message ?? "Klick fehlgeschlagen.", executed);
                        }

                        break;
                    }

                    case DoubleClickAction doubleClick:
                    {
                        var outcome = await _clickEngine.ClickAsync(
                            new ClickRequest(
                                doubleClick.Description ?? string.Empty,
                                ElementId: doubleClick.Id,
                                Kind: ClickKind.Double,
                                UiElements: uiElements),
                            cancellationToken).ConfigureAwait(true);

                        if (!outcome.Success)
                        {
                            return new ActionExecutionResult(false, outcome.Message ?? "Doppelklick fehlgeschlagen.", executed);
                        }

                        break;
                    }

                    case RightClickAction rightClick:
                    {
                        var outcome = await _clickEngine.ClickAsync(
                            new ClickRequest(
                                rightClick.Description ?? string.Empty,
                                ElementId: rightClick.Id,
                                Kind: ClickKind.Right,
                                UiElements: uiElements),
                            cancellationToken).ConfigureAwait(true);

                        if (!outcome.Success)
                        {
                            return new ActionExecutionResult(false, outcome.Message ?? "Rechtsklick fehlgeschlagen.", executed);
                        }

                        break;
                    }

                    case TypeTextAction typeText:
                    {
                        if (!_options.DryRun)
                        {
                            var text = typeText.Submit ? typeText.Text + "\n" : typeText.Text;
                            if (text.Length > 0)
                            {
                                await _input.TypeTextAsync(text, cancellationToken).ConfigureAwait(true);
                            }
                        }

                        break;
                    }

                    case HotkeyAction hotkey:
                    {
                        if (!HotkeyGesture.TryParse(hotkey.Keys, out var gesture))
                        {
                            return new ActionExecutionResult(false, $"Ungültiger Hotkey: {hotkey.Keys}", executed);
                        }

                        if (!_options.DryRun)
                        {
                            await _input.HotkeyAsync(gesture, cancellationToken).ConfigureAwait(true);
                        }

                        break;
                    }

                    case ScrollAction scroll:
                    {
                        if (!_options.DryRun)
                        {
                            var amount = Math.Clamp(scroll.Amount, 1, 20);
                            var point = MonitorService.GetCursorPosition();
                            switch (scroll.Direction)
                            {
                                case ScrollDirection.Up:
                                    await _input.ScrollAsync(point, amount, 0, cancellationToken).ConfigureAwait(true);
                                    break;
                                case ScrollDirection.Down:
                                    await _input.ScrollAsync(point, -amount, 0, cancellationToken).ConfigureAwait(true);
                                    break;
                                case ScrollDirection.Right:
                                    await _input.ScrollAsync(point, 0, amount, cancellationToken).ConfigureAwait(true);
                                    break;
                                case ScrollDirection.Left:
                                    await _input.ScrollAsync(point, 0, -amount, cancellationToken).ConfigureAwait(true);
                                    break;
                            }
                        }

                        break;
                    }

                    case VolumeAction volume:
                    {
                        if (!_options.DryRun)
                        {
                            await _input.VolumeAsync(volume.Command, cancellationToken).ConfigureAwait(true);
                        }

                        break;
                    }

                    case WaitAction wait:
                    {
                        await Task.Delay(Math.Clamp(wait.Ms, 0, 60_000), cancellationToken).ConfigureAwait(true);
                        break;
                    }

                    case SayAction say:
                    {
                        _overlays.ShowText(say.Text);
                        break;
                    }

                    case DoneAction done:
                    {
                        var summary = string.IsNullOrWhiteSpace(done.Summary) ? null : done.Summary.Trim();
                        return new ActionExecutionResult(true, summary, executed + 1);
                    }

                    default:
                        return new ActionExecutionResult(false, "Unbekannte Aktion.", executed);
                }

                executed++;
            }

            return new ActionExecutionResult(true, null, executed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new ActionExecutionResult(false, "Zeitüberschreitung bei der Gemini-Anfrage.", executed);
        }
        catch (GeminiRateLimitException)
        {
            return new ActionExecutionResult(false, "API-Limit erreicht.", executed);
        }
        catch (GeminiApiException ex)
        {
            AppLog.Warn($"Gemini-API-Fehler: HTTP {ex.StatusCode}: {ex.Message}");
            return new ActionExecutionResult(false, $"Gemini-Fehler (HTTP {ex.StatusCode}).", executed);
        }
        catch (GeminiResponseException ex)
        {
            AppLog.Warn($"Ungültige Gemini-Antwort: {ex.Message}");
            return new ActionExecutionResult(false, "Ungültige Antwort vom Modell.", executed);
        }
        catch (HttpRequestException ex)
        {
            AppLog.Warn($"Gemini nicht erreichbar: {ex.Message}");
            return new ActionExecutionResult(false, "Keine Verbindung zur Gemini-API.", executed);
        }
        catch (ActionParseException ex)
        {
            AppLog.Warn($"Aktionsplan ungültig: {ex.Message}");
            return new ActionExecutionResult(false, "Aktion konnte nicht gelesen werden.", executed);
        }
        catch (Exception ex)
        {
            AppLog.Error("Aktion fehlgeschlagen", ex);
            return new ActionExecutionResult(false, "Aktion fehlgeschlagen. Details im Log.", executed);
        }
    }
}
