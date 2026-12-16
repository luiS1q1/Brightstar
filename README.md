# Brightstar

Brightstar ist ein stiller, nativer Desktop-Agent für Windows 11 – gebaut mit C#/.NET 8, WPF und Win32-P/Invoke. Kein Python, kein WebView2, kein Electron.

Dieses Repository enthält **Meilenstein 1** (native Oberfläche, Overlays, Hotkeys, Capture, UI-Automation, Eingabe) und **Meilenstein 2** (Action-Schema, Gemini-Provider und 3-Stufen-Klick-Engine mit Google AI Studio Free Tier). Push-to-Talk und Spracherkennung nutzen weiterhin Mock-Provider.

## Funktionen

- **Top-Pill**: 180×48 px, 40×10-LED-Matrix mit drei Sinuswellen, `sin(πx)²`-Hüllkurve, Helligkeit nach Abstand, Glow bei Überlappung und Rand-Fade. Zustände: `hidden`, `idle`, `working`, `active`, `listening`, `text`. Text-Pill bis 420 px breit, maximal zwei Zeilen, Auto-Hide nach 3–4 s.
- **Custom-Cursor**: scharfer Vektor-Pfeil mit Mini-Pill (46×18 px, 12×4-Dots), optionalem 1–2-Wort-Label, Glide in 120–180 ms und weißem Klickring. Im Leerlauf vollständig unsichtbar.
- **Click-Through-Overlays**: randlos, `WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_NOACTIVATE`. Im Leerlauf sind **0 Fenster** sichtbar, nur das Tray-Icon.
- **Hotkeys**: Befehlszeile `Ctrl+Shift+Space`, Push-to-Talk `Alt+Space`, Not-Aus `Esc` ×2 innerhalb von 600 ms. Hotkeys sind in den Einstellungen konfigurierbar.
- **Capture**: DXGI Desktop Duplication mit GDI-Fallback, längste Kante standardmäßig 1280 px, JPEG-Qualität 75. Die DXGI-Duplication bleibt pro Monitor langlebig bestehen (D3D11-Device, Context, Staging-Texture, Duplication); bei ruhigem Desktop liefert ein kurzer Timeout (50 ms) sofort den letzten gültigen Frame. Neu aufgebaut wird nur bei Monitorwechsel, Auflösungsänderung oder `DXGI_ERROR_ACCESS_LOST` / `DXGI_ERROR_INVALID_CALL`.
- **UI Automation**: Liste sichtbarer, interaktiver Elemente des Vordergrundfensters im Format `#1 [Button] "Speichern" @(x,y,w,h)`. Ein `CacheRequest` liest alle Eigenschaften gebündelt (`Cached.*` statt vieler `Current.*`-COM-Aufrufe); der Harvest-Loop hat ein hartes Zeitbudget von 250 ms. Passwortfelder werden strikt als Erstes ausgeschlossen.
- **InputEngine**: `SendInput` für Click, DoubleClick, RightClick, Move, Scroll, Hotkey und TypeText (`KEYEVENTF_UNICODE`). Alle synthetischen Events tragen das `dwExtraInfo`-Tag `0x4253544152` („BSTAR“).
- **Action-Schema**: `click_id`, `click_target`, `double_click`, `right_click`, `type_text`, `hotkey`, `scroll`, `wait`, `say`, `done`. Der Parser akzeptiert einzelne Objekte, Arrays, `{"actions":[...]}`, Markdown-Codefences und JSON in Fließtext und validiert jedes Feld strikt.
- **3-Stufen-Klick-Engine**:
  1. **UIA-Direktklick** (< 10 ms): `click_id` oder eindeutiger Name-/Typ-Match klickt sofort in die Mitte der UIA-Bounding-Box.
  2. **Visuelles Grounding** (`gemini-4-hydrogen`): Screenshot + Zielbeschreibung → striktes JSON-Schema mit `found`, `x`, `y` (0..1000); Umrechnung auf physische Pixel über `CoordinateMapper`; Custom-Cursor gleitet mit Label „Klicke…“, Klickimpuls + echter Klick. Im `--dry-run` nur Cursor + Impuls.
  3. **Post-Click-Verifizierung** (`gemini-decision-2`, `POST /v1beta/decisions`, `noul`-Frage): ~200 ms nach dem Klick werden Vorher-/Nachher-Screenshot geprüft. Bei Wahrscheinlichkeit `< 0.5` gibt es **maximal einen** Retry mit frischem Screenshot und Hinweis an den Grounder; danach sauberer Abbruch mit kurzer deutscher Meldung in der Text-Pill.
- **Befehlsausführung**: Die Befehlszeile (`Ctrl+Shift+Space`) übersetzt den Befehl mit `gemini-3.5-flash-lite` in 1–3 Aktionen und führt sie aus. Währenddessen zeigt die Pill `working`, der Cursor erscheint nur bei aktiven Klicks; danach wird beides sofort ausgeblendet. `Esc` ×2 bricht laufende API-Aufrufe und Aktionen über `CancellationToken` ab.
- **Free-Tier-Stabilität**: HTTP 429 wird mit kurzem exponentiellen Backoff (500 ms, 1000 ms; `Retry-After` wird beachtet) erneut versucht; danach erscheint „API-Limit erreicht.“ in der Text-Pill. Fehlt der API-Key, erscheint ein klarer Hinweis.
- **Tray**: UI testen, Dry-Run starten, Einstellungen…, Beenden.
- **Konfiguration**: `%APPDATA%\Brightstar\config.json`; API-Key über `GEMINI_API_KEY` oder Einstellungen.

## Voraussetzungen

- Windows 10/11 (x64)
- .NET 8 SDK
- Für die Befehlsausführung: Gemini API-Key aus Google AI Studio (Free Tier). Der Key wird über `GEMINI_API_KEY` oder in den Einstellungen gesetzt.

## Build, Tests und Start

```powershell
dotnet build Brightstar.sln
dotnet test Brightstar.sln
dotnet run --project src/Brightstar.App
```

Alternativ direkt die gebaute App starten:

```powershell
.\src\Brightstar.App\bin\Debug\net8.0-windows\Brightstar.exe
```

## Kommandozeile

| Schalter | Wirkung |
| --- | --- |
| `--dry-run` | Echter Screenshot (DXGI/GDI) und echte UIA-Abfrage, Mock-Modell und Mock-STT, **kein** echter Maus-/Tastatur-Input. Schreibt `%LOCALAPPDATA%\Brightstar\logs\dry-run.log` und `dry-run-capture.jpg`. Solange die App läuft, führt sie auch Befehle im Dry-Run aus (nur Cursor + Impuls, kein echter Klick). |
| `--ui-preview` (Alias `--preview`) | Spielt die Oberfläche einmal durch: hidden → active → Cursor mit Klickring → idle → working → text → hidden. |
| `--settings` | Öffnet direkt die Einstellungen. |
| `--exit-after` | Beendet Brightstar nach Abschluss der einmaligen Aktion (`--dry-run`, `--ui-preview` oder `--settings`). Nützlich für Tests und Automatisierung. |

## Bedienung

- **Befehlszeile**: `Ctrl+Shift+Space` öffnet die Pill am oberen Bildschirmrand. Text eingeben und mit `Enter` abschicken; `Esc` schließt.
  - Ohne API-Key: „Kein Gemini API-Key gesetzt. Bitte in den Einstellungen hinterlegen.“
  - Mit API-Key: Der Planer übersetzt den Befehl in 1–3 Aktionen; die 3-Stufen-Klick-Engine führt Klicks aus und verifiziert visuelle Klicks.
  - Fehler werden kurz in der Text-Pill angezeigt, z. B. „API-Limit erreicht.“, „Gemini-Fehler (HTTP 404).“, „Keine Verbindung zur Gemini-API.“ oder „Klick hatte keine sichtbare Wirkung. Ich habe abgebrochen.“
- **Push-to-Talk**: `Alt+Space` gedrückt halten (Listening-Zustand mit Mock-Amplitude), loslassen zum Beenden. Der Tastendruck wird abgefangen, damit kein Systemmenü aufgeht.
- **Not-Aus**: zweimal `Esc` innerhalb von 600 ms. Bricht den laufenden Vorgang inklusive laufender Gemini-HTTP-Aufrufe ab, gibt gehaltene Eingaben frei und blendet Pill und Cursor sofort aus. `Esc` selbst wird nie geschluckt.
- **Tray-Menü** (Rechtsklick auf das Brightstar-Icon): UI testen, Dry-Run starten, Einstellungen…, Beenden.

> Hinweis: `Alt+Space` ist ein häufig belegter System- und Tool-Hotkey (z. B. Hex, PowerToys Run). Falls ein anderes Programm den Hotkey abfängt, in den Einstellungen einen anderen Push-to-Talk-Hotkey wählen.

## Konfiguration

Datei: `%APPDATA%\Brightstar\config.json` (wird beim ersten Start mit Standardwerten angelegt).

```json
{
  "geminiApiKey": null,
  "commandHotkey": "Ctrl+Shift+Space",
  "pushToTalkHotkey": "Alt+Space",
  "textDisplayDurationMs": 3600,
  "maxCaptureEdge": 1280,
  "jpegQuality": 75,
  "grounderModel": "gemini-4-hydrogen",
  "decisionModel": "gemini-decision-2",
  "fastModel": "gemini-3.5-flash-lite",
  "verifyVisualClicks": true,
  "debugClickLog": false
}
```

| Feld | Standard | Hinweise |
| --- | --- | --- |
| `geminiApiKey` | `null` | Optionaler lokaler Fallback. Die Umgebungsvariable `GEMINI_API_KEY` hat Vorrang. |
| `commandHotkey` | `Ctrl+Shift+Space` | Mindestens eine Modifikatortaste (`Ctrl`, `Shift`, `Alt`, `Win`). |
| `pushToTalkHotkey` | `Alt+Space` | Darf nicht mit `commandHotkey` übereinstimmen. |
| `textDisplayDurationMs` | `3600` | Auto-Hide für Text-Pills, 3000–4000 ms. |
| `maxCaptureEdge` | `1280` | Längste Kante des JPEG, 320–4096 px. |
| `jpegQuality` | `75` | JPEG-Qualität, 30–95. |
| `grounderModel` | `gemini-4-hydrogen` | Modell für visuelles Grounding (Stufe 2). |
| `decisionModel` | `gemini-decision-2` | Modell für die Post-Click-Verifizierung (Stufe 3, Decisions API). |
| `fastModel` | `gemini-3.5-flash-lite` | Modell für die Befehls-Übersetzung in 1–3 Aktionen. |
| `verifyVisualClicks` | `true` | Schaltet die Stufe-3-Verifizierung ein oder aus. |
| `debugClickLog` | `false` | Schreibt Klick-Debugzeilen nach `%LOCALAPPDATA%\Brightstar\logs\clicks.jsonl`. |

Logs und Dry-Run-Dateien liegen unter `%LOCALAPPDATA%\Brightstar\logs\`. Bei `debugClickLog = true` protokolliert `clicks.jsonl` pro Klick Stufe (1/2), Latenz in ms, Koordinaten, Verify-Score, Retries, Ziel und Dry-Run-Flag.

## Architektur

```
Brightstar.sln
├─ src/Brightstar.Core/          Klassenbibliothek ohne UI-Abhängigkeit (außer WPF-Assemblies für UIA)
│  ├─ Capture/                   Langlebige DXGI-Capture mit Frame-Cache, GDI-Fallback, CoordinateMapper
│  ├─ Automation/                UIA-Service mit CacheRequest + 250-ms-Budget, Filter (Passwortfelder ausgeschlossen)
│  ├─ Input/                     SendInput-Engine mit dwExtraInfo-Tag
│  ├─ Actions/                   Stark typisiertes Action-Schema, JSON-Parser, Codefence-Extraktion
│  ├─ Click/                     3-Stufen-ClickEngine, UiElementMatcher, ActionExecutor, ClickDebugLog
│  ├─ Providers/Gemini/          GeminiApiClient (HttpClient, 429-Backoff), Grounder, Decision, SingleStepPlanner
│  ├─ Hotkeys/                   Double-Escape-Detector, Low-Level-Keyboard-Hook
│  ├─ Visualization/             Deterministische LED-Matrix-Engine (40×10 und 12×4)
│  ├─ Configuration/             ConfigStore, HotkeyGesture, BrightstarConfig
│  ├─ Interop/                   NativeMethods, MonitorService, OverlayPlacementMath
│  └─ Models/, Audio/, Overlay/, Diagnostics/
├─ src/Brightstar.App/           WPF-Anwendung (Brightstar.exe)
│  ├─ Overlays/                  TopPillWindow, AgentCursorWindow, OverlayManager, Drawing
│  ├─ Windows/                   CommandPaletteWindow, SettingsWindow
│  ├─ Services/                  TrayIconService, GlobalHotkeyService, HotkeyCoordinator
│  └─ BrightstarRuntime.cs       Ablaufsteuerung, Hotkeys, Befehlspipeline, Vorschau, Dry-Run, Not-Aus
└─ tests/Brightstar.Tests/       xUnit-Tests
```

Der Gemini-Zugriff läuft vollständig über `HttpClient` (keine SDK-Abhängigkeit): `POST /v1beta/models/{model}:generateContent` mit Header `x-goog-api-key` und `responseJsonSchema` für Grounder und Planer sowie `POST /v1beta/decisions` mit einer `noul`-Frage für die Verifizierung. Die Overlays zeichnen pro Frame über `DrawingVisual` (`CompositionTarget.Rendering`) und werden physisch per `SetWindowPos` auf dem aktiven Monitor platziert.

## Tests

`dotnet test Brightstar.sln` führt 189 Unit-Tests aus (0 Fehler, 0 Warnungen im Build):

- `CoordinateMapperTests`: normierte 0..1000-Koordinaten, negative Multi-Monitor-Ursprünge, DPI-/JPEG-Skalierung, Rechtecke
- `UiElementFilterTests` und `UiAutomationCacheTests`: interaktive Typen, Passwort-Ausschluss zuerst, gecachte Kandidaten, 250-ms-Budget
- `ActionParserTests`: alle Action-Typen, Codefences, Fließtext, verschachtelte Strings, ungültige Aktionen
- `ClickEngineTests`: UIA-Direktklick, eindeutiger Name-/Typ-Match, Grounder-Fallback, Koordinaten-Mapping, Verify-Retry-Limit = 1, Schwellenwert, Dry-Run, Debug-Log
- `ActionExecutorTests`: Aktionsreihenfolge, `done`, Tippen mit Enter, Hotkey/Scroll, `say`, Dry-Run, Fehlermeldungen
- `GeminiProvidersTests`: 429-Backoff und Erschöpfung, `Retry-After`, Fehlerstatus, Decisions-`noul`-Request/-Antwort, Grounder-Schema, Planer-Schema
- `LedMatrixEngineTests`: Hüllkurve, Wellen, Zustände, Überlappungs-Glow, Mini-Matrix
- `DoubleEscapeDetectorTests`: 600-ms-Fenster, Auto-Repeat, Reset
- `HotkeyGestureTests`: Parsing, Normalisierung, Win32-Modifikatoren
- `ConfigStoreTests`: Standardwerte, Roundtrip, Clamping, defektes JSON, API-Key-Vorrang, Modell-IDs
- `OverlayPlacementMathTests`: Top-Pill-, Dialog- und Cursor-Platzierung bei 100 %, 125 %, 150 % und negativen Monitorpositionen

## Grenzen von Meilenstein 2

- Der Planer ist ein Single-Step-Planer: Er übersetzt einen Befehl in 1–3 Aktionen, ohne mehrstufige Rückkopplung mit dem Modell.
- Nur visuelle Klicks (Stufe 2) werden verifiziert; UIA-Direktklicks (Stufe 1) und Tastatur-/Scroll-Aktionen nicht.
- Das Grounding nutzt bewusst ein strenges JSON-Schema statt des `computer_use`-Tools, damit `found`, `x` und `y` direkt und deterministisch zurückkommen.
- Push-to-Talk nutzt weiterhin eine Mock-Amplitude; ein echtes Mikrofon und echte Spracherkennung sind noch nicht angebunden.
- Der API-Key wird lokal in `config.json` gespeichert; die Umgebungsvariable `GEMINI_API_KEY` wird bevorzugt.
- Die Modell-IDs sind frei konfigurierbar; die Standardwerte (`gemini-4-hydrogen`, `gemini-decision-2`, `gemini-3.5-flash-lite`) setzen Zugriff im Google-AI-Studio-Free-Tier voraus.
