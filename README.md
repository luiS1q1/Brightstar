# Brightstar

Brightstar ist ein stiller, nativer Desktop-Agent für Windows 11 – gebaut mit C#/.NET 8, WPF und Win32-P/Invoke. Kein Python, kein WebView2, kein Electron.

Dieses Repository enthält **Meilenstein 1** (native Oberfläche, Overlays, Hotkeys, Capture, UI-Automation, Eingabe), **Meilenstein 2** (Action-Schema, Gemini-Provider und 3-Stufen-Klick-Engine mit Google AI Studio Free Tier) und **Meilenstein 3** (Multi-LLM-Orchestrierung mit lokalem Instant-Matcher, Router, Fast Brain, Slow Brain und Live-Barge-in). Push-to-Talk und Spracherkennung nutzen weiterhin Mock-Provider.

## Funktionen

- **Top-Pill**: 180×48 px, 40×10-LED-Matrix mit drei Sinuswellen, `sin(πx)²`-Hüllkurve, Helligkeit nach Abstand, Glow bei Überlappung und Rand-Fade. Zustände: `hidden`, `idle`, `working`, `active`, `listening`, `text`. Text-Pill bis 420 px breit, maximal zwei Zeilen, Auto-Hide nach 3–4 s.
- **Custom-Cursor**: scharfer Vektor-Pfeil mit Mini-Pill (46×18 px, 12×4-Dots), optionalem 1–2-Wort-Label, Glide in 120–180 ms und weißem Klickring. Im Leerlauf vollständig unsichtbar. Jeder Klick – auch der UIA-Direktklick in Stufe 1 – zeigt den Cursor-Glide samt Impuls und blendet den Cursor danach wieder aus.
- **Click-Through-Overlays**: randlos, `WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_NOACTIVATE`. Im Leerlauf sind **0 Fenster** sichtbar, nur das Tray-Icon.
- **Hotkeys**: Befehlszeile `Ctrl+Shift+Space`, Push-to-Talk `Alt+Space`, Not-Aus `Esc` ×2 innerhalb von 600 ms. Hotkeys sind in den Einstellungen konfigurierbar.
- **Capture**: DXGI Desktop Duplication mit GDI-Fallback, längste Kante standardmäßig 1280 px, JPEG-Qualität 75. Die DXGI-Duplication bleibt pro Monitor langlebig bestehen (D3D11-Device, Context, Staging-Texture, Duplication); bei ruhigem Desktop liefert ein kurzer Timeout (50 ms) sofort den letzten gültigen Frame. Neu aufgebaut wird nur bei Monitorwechsel, Auflösungsänderung oder `DXGI_ERROR_ACCESS_LOST` / `DXGI_ERROR_INVALID_CALL`.
- **UI Automation**: Liste sichtbarer, interaktiver Elemente des Vordergrundfensters im Format `#1 [Button] "Speichern" @(x,y,w,h)`. Ein `CacheRequest` liest alle Eigenschaften gebündelt (`Cached.*` statt vieler `Current.*`-COM-Aufrufe); der Harvest-Loop hat ein hartes Zeitbudget von 250 ms. Passwortfelder werden strikt als Erstes ausgeschlossen.
- **InputEngine**: `SendInput` für Click, DoubleClick, RightClick, Move, Scroll, Hotkey und TypeText (`KEYEVENTF_UNICODE`). Neu sind Media-Lautstärketasten (`VolumeAsync`: `VK_VOLUME_UP`, `VK_VOLUME_DOWN`, `VK_VOLUME_MUTE`) und Hotkeys ohne Modifikator für Aktions-Tasten wie `F5`. Alle synthetischen Events tragen das `dwExtraInfo`-Tag `0x4253544152` („BSTAR“).
- **Action-Schema**: `click_id`, `click_target`, `double_click`, `right_click`, `type_text`, `hotkey`, `scroll`, `volume`, `wait`, `say`, `done`. Der Parser akzeptiert einzelne Objekte, Arrays, `{"actions":[...]}`, Markdown-Codefences und JSON in Fließtext und validiert jedes Feld strikt.
- **3-Stufen-Klick-Engine**:
  1. **UIA-Direktklick**: `click_id` oder eindeutiger Name-/Typ-Match klickt in die Mitte der UIA-Bounding-Box. Der Custom-Cursor gleitet (~130 ms) zum Ziel, zeigt den weißen Klickimpuls und wird danach ausgeblendet – live und im `--dry-run`.
  2. **Visuelles Grounding** (`gemini-4-hydrogen`): Screenshot + Zielbeschreibung → striktes JSON-Schema mit `found`, `x`, `y` (0..1000); Umrechnung auf physische Pixel über `CoordinateMapper`; Custom-Cursor gleitet mit Label „Klicke…“, Klickimpuls + echter Klick. Im `--dry-run` nur Cursor + Impuls.
  3. **Post-Click-Verifizierung** (`gemini-decision-2`, `POST /v1beta/decisions`, `noul`-Frage nur mit `type` und `instructions`): ~200 ms nach dem Klick werden Vorher-/Nachher-Screenshot geprüft. Bei Wahrscheinlichkeit `< 0.5` gibt es **maximal einen** Retry mit frischem Screenshot und Hinweis an den Grounder; danach sauberer Abbruch mit kurzer deutscher Meldung in der Text-Pill.
- **Multi-LLM-Orchestrierung (Meilenstein 3)**:
  - **Stufe 0 – InstantCommandMatcher**: deterministischer lokaler Matcher (< 5 ms, 0 API-Calls) noch vor jedem LLM-Aufruf. Erkennt deutsche Sofortbefehle case-insensitiv und tolerant gegenüber Satzzeichen/Füllwörtern wie „bitte“ oder „mal“: Scrollen (`scroll(e) runter/nach unten/weiter runter`, `scroll(e) hoch/nach oben/etwas hoch`), Browser/Navigation (`neuer tab` → `Ctrl+T`, `tab schließen` → `Ctrl+W`, `nächster tab` → `Ctrl+Tab`, `vorheriger tab` → `Ctrl+Shift+Tab`, `zurück` → `Alt+Left`, `vor` → `Alt+Right`, `aktualisieren/neu laden` → `F5`), Editieren (`kopieren`, `einfügen`, `ausschneiden`, `rückgängig`, `alles markieren`) und System (`lauter`, `leiser`, `stumm`, `stopp`/`abbrechen`). Sofortbefehle funktionieren auch ohne API-Key.
  - **Stufe 1 – Router** (`gemini-decision-2`, Decisions API): `choice`-Frage mit den drei Optionen `fast`, `slow` und `answer_only` inklusive `criteria`-Beschreibungen auf Basis von deutschem Befehl, aktivem Fenstertitel und aktuellem Screenshot. Bei API-Fehlern fällt der Router auf `fast` zurück, damit der Agent nicht blockiert.
  - **Stufe 2 – Fast Brain** (`gemini-3.5-flash-lite`, `thinkingConfig.thinkingBudget = 0`): übersetzt Befehl + Screenshot + UIA-Liste in 1–2 sofort ausführbare Aktionen (bevorzugt `click_id`, sonst `click_target`) oder eine knappe deutsche `say`-Antwort (`answer_only`). Bewertet außerdem Barge-in-Unterbrechungen sofort: `abort`, `correct_and_continue` (1–2 Korrektur-Aktionen + Slow Brain mit aktualisiertem Ziel/Kontext fortsetzen) oder `replace_task`.
  - **Stufe 3 – Slow Brain** (`gemini-4-hydrogen`, Reasoning aktiv): adaptiver Multi-Step-Loop bis `maxSlowBrainSteps` (Standard 12). Jede Runde erhält Ziel, bisherigen Schrittverlauf (Zusammenfassung + Ergebnis/Fehler), frischen Screenshot und frischen UIA-Snapshot und liefert 1–3 Aktionen, optional einen Status (max. 4 Wörter) und `done` mit Zusammenfassung. Jede Aktion läuft über den bestehenden `ActionExecutor` / die `ClickEngine`. Bei erreichter Maximal-Schrittzahl sauberer Abbruch mit kurzer deutscher Meldung.
- **Barge-in**: Kommt während eines laufenden Auftrags ein neuer Befehl über die Befehlszeile herein, wird der laufende Run sofort über sein `CancellationToken` pausiert. Das Fast Brain wertet die Unterbrechung auf Basis von laufendem Ziel, neuer Eingabe und aktuellem Screen aus und führt Abbruch, Korrektur (weiter mit Slow Brain) oder den neuen Auftrag nahtlos aus.
- **Overlay-Zustände im Betrieb**: Während des Arbeitens zeigt die Top-Pill `working`; kurze Antworten erscheinen über `text`; nach Abschluss ohne Text oder bei `Esc` ×2 werden Pill und Custom-Cursor sofort vollständig auf `hidden` ausgeblendet.
- **Free-Tier-Stabilität**: HTTP 429 wird mit kurzem exponentiellen Backoff (500 ms, 1000 ms; `Retry-After` wird beachtet) erneut versucht; danach erscheint „API-Limit erreicht.“ in der Text-Pill. Fehlt der API-Key, erscheint bei LLM-Befehlen ein klarer Hinweis.
- **Tray**: UI testen, Dry-Run starten, Einstellungen…, Beenden.
- **Konfiguration**: `%APPDATA%\Brightstar\config.json`; API-Key über `GEMINI_API_KEY` oder Einstellungen.

## Voraussetzungen

- Windows 10/11 (x64)
- .NET 8 SDK
- Für LLM-Befehle: Gemini API-Key aus Google AI Studio (Free Tier). Der Key wird über `GEMINI_API_KEY` oder in den Einstellungen gesetzt. Lokale Sofortbefehle (Stufe 0) brauchen keinen Key.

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
  - Lokale Sofortbefehle (z. B. „scroll runter“, „neuer Tab“, „kopieren“, „lauter“, „stopp“) laufen ohne API-Call und ohne API-Key.
  - Alle anderen Befehle gehen an den Router und danach an das Fast Brain oder das Slow Brain.
  - Ein neuer Befehl während eines laufenden Auftrags löst Barge-in aus: pausieren → Fast Brain befragt → abbrechen, korrigieren und fortsetzen oder neuen Auftrag starten.
  - Fehler werden kurz in der Text-Pill angezeigt, z. B. „API-Limit erreicht.“, „Gemini-Fehler (HTTP 404).“, „Keine Verbindung zur Gemini-API.“, „Aktion konnte nicht gelesen werden.“ oder „Maximale Schrittzahl erreicht. Ich habe abgebrochen.“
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
  "routerModel": "gemini-decision-2",
  "fastModel": "gemini-3.5-flash-lite",
  "slowModel": "gemini-4-hydrogen",
  "maxSlowBrainSteps": 12,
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
| `grounderModel` | `gemini-4-hydrogen` | Modell für visuelles Grounding (Klick-Stufe 2). |
| `decisionModel` | `gemini-decision-2` | Modell für die Post-Click-Verifizierung (Klick-Stufe 3, Decisions API). |
| `routerModel` | `gemini-decision-2` | Modell für den Router (Stufe 1, Decisions API, `choice`-Frage). |
| `fastModel` | `gemini-3.5-flash-lite` | Modell für das Fast Brain (Stufe 2); alternativ z. B. `gemini-3.8-flash`. |
| `slowModel` | `gemini-4-hydrogen` | Reasoning-Modell für das Slow Brain (Stufe 3). |
| `maxSlowBrainSteps` | `12` | Maximale Schritte des Slow-Brain-Loops pro Auftrag, 1–30. |
| `verifyVisualClicks` | `true` | Schaltet die Post-Click-Verifizierung ein oder aus. |
| `debugClickLog` | `false` | Schreibt Klick-Debugzeilen nach `%LOCALAPPDATA%\Brightstar\logs\clicks.jsonl`. |

Modell-IDs sind frei konfigurierbar; ein `models/`-Präfix wird entfernt, leere Werte fallen auf den Standard zurück. Logs und Dry-Run-Dateien liegen unter `%LOCALAPPDATA%\Brightstar\logs\`. Bei `debugClickLog = true` protokolliert `clicks.jsonl` pro Klick Stufe (1/2), Latenz in ms, Koordinaten, Verify-Score, Retries, Ziel und Dry-Run-Flag.

## Architektur

```
Brightstar.sln
├─ src/Brightstar.Core/          Klassenbibliothek ohne UI-Abhängigkeit (außer WPF-Assemblies für UIA)
│  ├─ Capture/                   Langlebige DXGI-Capture mit Frame-Cache, GDI-Fallback, CoordinateMapper
│  ├─ Automation/                UIA-Service mit CacheRequest + 250-ms-Budget, Filter (Passwortfelder ausgeschlossen)
│  ├─ Input/                     SendInput-Engine mit dwExtraInfo-Tag, Media-Lautstärketasten
│  ├─ Actions/                   Stark typisiertes Action-Schema inkl. volume, JSON-Parser, Codefence-Extraktion
│  ├─ Click/                     3-Stufen-ClickEngine (Cursor-Feedback auch bei UIA), UiElementMatcher, ActionExecutor, ClickDebugLog
│  ├─ Orchestration/             InstantCommandMatcher (Stufe 0), AgentOrchestrator (Router/Fast/Slow, Barge-in)
│  ├─ Providers/Gemini/          GeminiApiClient (HttpClient, 429-Backoff), Grounder, Decision, SingleStepPlanner,
│  │                             Router, FastBrain (thinkingBudget 0), SlowBrain (Reasoning)
│  ├─ Hotkeys/                   Double-Escape-Detector, Low-Level-Keyboard-Hook
│  ├─ Visualization/             Deterministische LED-Matrix-Engine (40×10 und 12×4)
│  ├─ Configuration/             ConfigStore, HotkeyGesture, BrightstarConfig
│  ├─ Interop/                   NativeMethods, MonitorService, ForegroundWindowInfo, OverlayPlacementMath
│  └─ Models/, Audio/, Overlay/, Diagnostics/
├─ src/Brightstar.App/           WPF-Anwendung (Brightstar.exe)
│  ├─ Overlays/                  TopPillWindow, AgentCursorWindow, OverlayManager, Drawing
│  ├─ Windows/                   CommandPaletteWindow, SettingsWindow
│  ├─ Services/                  TrayIconService, GlobalHotkeyService, HotkeyCoordinator
│  └─ BrightstarRuntime.cs       Ablaufsteuerung, Hotkeys, Orchestrator-Sitzung, Vorschau, Dry-Run, Not-Aus
└─ tests/Brightstar.Tests/       xUnit-Tests
```

Der Gemini-Zugriff läuft vollständig über `HttpClient` (keine SDK-Abhängigkeit): `POST /v1beta/models/{model}:generateContent` mit Header `x-goog-api-key` und `responseJsonSchema` für Grounder, Fast Brain und Slow Brain sowie `POST /v1beta/decisions` mit `noul`-Frage (nur `type` + `instructions`) für die Verifizierung und `choice`-Frage (3 Optionen + `criteria`) für den Router. Das Fast Brain sendet `thinkingConfig.thinkingBudget = 0`, das Slow Brain Reasoning mit `thinkingBudget = -1`. Die Overlays zeichnen pro Frame über `DrawingVisual` (`CompositionTarget.Rendering`) und werden physisch per `SetWindowPos` auf dem aktiven Monitor platziert.

## Tests

`dotnet test Brightstar.sln` führt 280 Unit-Tests aus (0 Fehler, 0 Warnungen im Build):

- `CoordinateMapperTests`: normierte 0..1000-Koordinaten, negative Multi-Monitor-Ursprünge, DPI-/JPEG-Skalierung, Rechtecke
- `UiElementFilterTests` und `UiAutomationCacheTests`: interaktive Typen, Passwort-Ausschluss zuerst, gecachte Kandidaten, 250-ms-Budget
- `ActionParserTests`: alle Action-Typen inkl. `volume` und `F5`, Codefences, Fließtext, verschachtelte Strings, ungültige Aktionen
- `ClickEngineTests`: UIA-Direktklick mit Cursor-Glide/Impuls/Hide (live und Dry-Run), eindeutiger Name-/Typ-Match, Grounder-Fallback, Koordinaten-Mapping, Verify-Retry-Limit = 1, Schwellenwert, Dry-Run, Debug-Log
- `ActionExecutorTests`: Aktionsreihenfolge, `done`, Tippen mit Enter, Hotkey/Scroll, `say`, Dry-Run, Fehlermeldungen
- `GeminiProvidersTests`: 429-Backoff und Erschöpfung, `Retry-After`, Fehlerstatus, Decisions-`noul`-Request ohne `criteria`/-Antwort, Grounder-Schema, Planer-Schema
- `InstantCommandMatcherTests`: alle deutschen Befehlsgruppen (Scrollen, Tabs/Navigation, Editieren, Lautstärke, `stopp`/`abbrechen`), Füllwörter/Satzzeichen/Groß-Kleinschreibung, unbekannte Befehle
- `OrchestrationProvidersTests`: Router-`choice`-Request (3 Optionen + `criteria`) und Parsing, Router-Fallback auf `fast` bei API-Fehler, Fast-Brain-`thinkingBudget = 0`, Direct- und `answer_only`-Antworten, Barge-in-Parsing, Slow-Brain-Request mit Reasoning und Verlauf, Status-Kürzung auf 4 Wörter, `done`/Fehlerfälle
- `AgentOrchestratorTests`: Stufe 0 ohne API-Calls, Fast-Route mit Cursor-Feedback und Text-Pill, `answer_only`, Slow-Brain-Multi-Step-Loop mit frischen Captures/UIA-Snapshots, `MaxSlowBrainSteps`-Abbruch, Barge-in `abort` (echtes Pausieren per `CancellationToken`) sowie `correct_and_continue` und `replace_task`
- `LedMatrixEngineTests`: Hüllkurve, Wellen, Zustände, Überlappungs-Glow, Mini-Matrix
- `DoubleEscapeDetectorTests`: 600-ms-Fenster, Auto-Repeat, Reset
- `HotkeyGestureTests`: Parsing, Normalisierung, Win32-Modifikatoren, Aktions-Hotkeys ohne Modifikator (`F5`)
- `ConfigStoreTests`: Standardwerte, Roundtrip, Clamping, defektes JSON, API-Key-Vorrang, Modell-IDs inkl. Router/Slow/`maxSlowBrainSteps`
- `OverlayPlacementMathTests`: Top-Pill-, Dialog- und Cursor-Platzierung bei 100 %, 125 %, 150 % und negativen Monitorpositionen

## Grenzen von Meilenstein 3

- Der Slow-Brain-Loop ist auf `maxSlowBrainSteps` Runden begrenzt (Standard 12) und bricht danach mit einer kurzen Meldung ab.
- Der Router fällt bei API-Fehlern auf `fast` zurück; dadurch kann eine komplexe Aufgabe im Fehlerfall als Fast-Brain-Aufgabe laufen und dort scheitern.
- Barge-in wird über die Befehlszeile ausgelöst; Push-to-Talk ist weiterhin nur ein Mock mit Amplitude, die Sprachsteuerung ist noch nicht angebunden.
- Die UIA-Direktklicks (Stufe 1) werden nicht per Nachher-Screenshot verifiziert; nur visuelle Klicks (Stufe 2) laufen durch die Post-Click-Verifizierung.
- API-Fehler in Fast-/Slow-Brain-Antworten werden als kurze deutsche Meldungen in der Text-Pill angezeigt; Details stehen im Log unter `%LOCALAPPDATA%\Brightstar\logs\`.
- Der API-Key wird lokal in `config.json` gespeichert; die Umgebungsvariable `GEMINI_API_KEY` wird bevorzugt.
- Die Modell-IDs sind frei konfigurierbar; die Standardwerte (`gemini-4-hydrogen`, `gemini-decision-2`, `gemini-3.5-flash-lite`) setzen Zugriff im Google-AI-Studio-Free-Tier voraus.
