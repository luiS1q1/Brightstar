# Brightstar

Brightstar ist ein stiller, nativer Desktop-Agent für Windows 11 – gebaut mit C#/.NET 8, WPF und Win32-P/Invoke. Kein Python, kein WebView2, kein Electron.

Dieses Repository enthält **Meilenstein 1**: die vollständige native Oberfläche, Overlays, Hotkeys, Capture-, UI-Automation- und Eingabe-Grundlage sowie Konfiguration, Dry-Run, UI-Vorschau und Unit-Tests. Modell und Spracherkennung sind in Meilenstein 1 noch Mock-Provider; die eigentliche Agent-Ausführung folgt in Meilenstein 2.

## Funktionen

- **Top-Pill**: 180×48 px, 40×10-LED-Matrix mit drei Sinuswellen, `sin(πx)²`-Hüllkurve, Helligkeit nach Abstand, Glow bei Überlappung und Rand-Fade. Zustände: `hidden`, `idle`, `working`, `active`, `listening`, `text`. Text-Pill bis 420 px breit, maximal zwei Zeilen, Auto-Hide nach 3–4 s.
- **Custom-Cursor**: scharfer Vektor-Pfeil mit Mini-Pill (46×18 px, 12×4-Dots), optionalem 1–2-Wort-Label, Glide in 120–180 ms und weißem Klickring. Im Leerlauf vollständig unsichtbar.
- **Click-Through-Overlays**: randlos, `WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_NOACTIVATE`. Im Leerlauf sind **0 Fenster** sichtbar, nur das Tray-Icon.
- **Hotkeys**: Befehlszeile `Ctrl+Shift+Space`, Push-to-Talk `Alt+Space`, Not-Aus `Esc` ×2 innerhalb von 600 ms. Hotkeys sind in den Einstellungen konfigurierbar.
- **Capture**: DXGI Desktop Duplication mit GDI-Fallback, längste Kante standardmäßig 1280 px, JPEG-Qualität 75. Normierte 0..1000-Koordinaten werden auf physische Multi-Monitor-/DPI-Pixel abgebildet.
- **UI Automation**: Liste sichtbarer, interaktiver Elemente des Vordergrundfensters im Format `#1 [Button] "Speichern" @(x,y,w,h)`. Passwortfelder werden strikt ausgeschlossen.
- **InputEngine**: `SendInput` für Click, DoubleClick, RightClick, Move, Scroll, Hotkey und TypeText (`KEYEVENTF_UNICODE`). Alle synthetischen Events tragen das `dwExtraInfo`-Tag `0x4253544152` („BSTAR“).
- **Tray**: UI testen, Dry-Run starten, Einstellungen…, Beenden.
- **Konfiguration**: `%APPDATA%\Brightstar\config.json`; API-Key über `GEMINI_API_KEY` oder Einstellungen.

## Voraussetzungen

- Windows 10/11 (x64)
- .NET 8 SDK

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
| `--dry-run` | Echter Screenshot (DXGI/GDI) und echte UIA-Abfrage, Mock-Modell und Mock-STT, **kein** echter Maus-/Tastatur-Input. Schreibt `%LOCALAPPDATA%\Brightstar\logs\dry-run.log` und `dry-run-capture.jpg`. |
| `--ui-preview` (Alias `--preview`) | Spielt die Oberfläche einmal durch: hidden → active → Cursor mit Klickring → idle → working → text → hidden. |
| `--settings` | Öffnet direkt die Einstellungen. |
| `--exit-after` | Beendet Brightstar nach Abschluss der einmaligen Aktion (`--dry-run`, `--ui-preview` oder `--settings`). Nützlich für Tests und Automatisierung. |

## Bedienung

- **Befehlszeile**: `Ctrl+Shift+Space` öffnet die Pill am oberen Bildschirmrand. Text eingeben und mit `Enter` abschicken; `Esc` schließt. In Meilenstein 1 bestätigt Brightstar den Empfang; die Ausführung folgt in Meilenstein 2.
- **Push-to-Talk**: `Alt+Space` gedrückt halten (Listening-Zustand mit Mock-Amplitude), loslassen zum Beenden. Der Tastendruck wird abgefangen, damit kein Systemmenü aufgeht.
- **Not-Aus**: zweimal `Esc` innerhalb von 600 ms. Bricht den laufenden Vorgang ab, gibt gehaltene Eingaben frei und blendet Pill und Cursor sofort aus. `Esc` selbst wird nie geschluckt.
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
  "jpegQuality": 75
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

Logs und Dry-Run-Dateien liegen unter `%LOCALAPPDATA%\Brightstar\logs\`.

## Architektur

```
Brightstar.sln
├─ src/Brightstar.Core/          Klassenbibliothek ohne UI-Abhängigkeit (außer WPF-Assemblies für UIA)
│  ├─ Capture/                   DXGI-Capture, GDI-Fallback, CoordinateMapper
│  ├─ Automation/                UI-Automation-Service und Filter (Passwortfelder ausgeschlossen)
│  ├─ Input/                     SendInput-Engine mit dwExtraInfo-Tag
│  ├─ Hotkeys/                   Double-Escape-Detector, Low-Level-Keyboard-Hook
│  ├─ Visualization/             Deterministische LED-Matrix-Engine (40×10 und 12×4)
│  ├─ Configuration/             ConfigStore, HotkeyGesture
│  ├─ Interop/                   NativeMethods, MonitorService, OverlayPlacementMath
│  └─ Models/, Audio/, Overlay/, Diagnostics/
├─ src/Brightstar.App/           WPF-Anwendung (Brightstar.exe)
│  ├─ Overlays/                  TopPillWindow, AgentCursorWindow, OverlayManager, Drawing
│  ├─ Windows/                   CommandPaletteWindow, SettingsWindow
│  ├─ Services/                  TrayIconService, GlobalHotkeyService, HotkeyCoordinator
│  └─ BrightstarRuntime.cs       Ablaufsteuerung, Hotkeys, Vorschau, Dry-Run, Not-Aus
└─ tests/Brightstar.Tests/       xUnit-Tests
```

Die Overlays zeichnen pro Frame über `DrawingVisual` (`CompositionTarget.Rendering`) und werden physisch per `SetWindowPos` auf dem aktiven Monitor platziert. Die DPI-/Multi-Monitor-Rechnung liegt testbar in `OverlayPlacementMath`.

## Tests

`dotnet test Brightstar.sln` führt 98 Unit-Tests aus:

- `CoordinateMapperTests`: normierte 0..1000-Koordinaten, negative Multi-Monitor-Ursprünge, DPI-/JPEG-Skalierung, Rechtecke
- `UiElementFilterTests`: interaktive Typen, Nummerierung, Passwort-Ausschluss, Prompt-Zeilen
- `LedMatrixEngineTests`: Hüllkurve, Wellen, Zustände, Überlappungs-Glow, Mini-Matrix
- `DoubleEscapeDetectorTests`: 600-ms-Fenster, Auto-Repeat, Reset
- `HotkeyGestureTests`: Parsing, Normalisierung, Win32-Modifikatoren
- `ConfigStoreTests`: Standardwerte, Roundtrip, Clamping, defektes JSON, API-Key-Vorrang
- `OverlayPlacementMathTests`: Top-Pill-, Dialog- und Cursor-Platzierung bei 100 %, 125 %, 150 % und negativen Monitorpositionen

## Grenzen von Meilenstein 1

- Modell und Spracherkennung sind Mock-Provider; es werden keine echten Gemini-Aufrufe gesendet.
- Die Befehlszeile bestätigt nur den Empfang; die Ausführung von Agent-Aktionen folgt in Meilenstein 2.
- Push-to-Talk nutzt eine Mock-Amplitude; ein echtes Mikrofon ist noch nicht angebunden.
- Die InputEngine ist vollständig implementiert, aber noch nicht mit dem Modell verbunden.
- Der API-Key wird lokal in `config.json` gespeichert; die Umgebungsvariable `GEMINI_API_KEY` wird bevorzugt.
