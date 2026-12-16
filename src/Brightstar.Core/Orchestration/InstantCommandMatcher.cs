using System.Text;
using System.Text.RegularExpressions;
using Brightstar.Core.Actions;

namespace Brightstar.Core.Orchestration;

public enum InstantCommandKind
{
    None,
    Actions,
    Cancel
}

/// <summary>Result of the stage 0 instant matcher: actions, cancel or no match.</summary>
public sealed record InstantCommandResult(InstantCommandKind Kind, IReadOnlyList<AgentAction> Actions)
{
    public static InstantCommandResult NoMatch { get; } = new(InstantCommandKind.None, Array.Empty<AgentAction>());

    public static InstantCommandResult Cancel { get; } = new(InstantCommandKind.Cancel, Array.Empty<AgentAction>());

    public bool Matched => Kind != InstantCommandKind.None;

    public bool IsCancel => Kind == InstantCommandKind.Cancel;

    public static InstantCommandResult Run(params AgentAction[] actions) => new(InstantCommandKind.Actions, actions);
}

/// <summary>
/// Stage 0: deterministic local matcher for frequent German instant commands. Runs in well under
/// 5 ms with zero API calls. Tolerates case, punctuation and fillers such as "bitte" or "mal".
/// </summary>
public static class InstantCommandMatcher
{
    private static readonly HashSet<string> Fillers = new(StringComparer.Ordinal)
    {
        "bitte", "mal", "doch", "eben", "kurz", "schnell", "einfach", "jetzt", "einmal", "los",
        "gern", "gerne", "mir", "mich", "ich", "du", "kannst", "könntest", "koenntest",
        "würdest", "wuerdest", "möchte", "moechte", "will", "für", "fuer",
        "einen", "eine", "den", "die", "der", "das", "dem"
    };

    private static readonly Regex CancelPattern = R(
        @"^(stopp|stop|abbrechen|abort|cancel|halt|halt an|anhalten|notaus|not aus|brich ab|brich es ab|" +
        @"hör auf|hoer auf|höre auf|hoere auf|aufhören|aufhoeren)$");

    // ---- Scrollen --------------------------------------------------------------------------
    private static readonly Regex ScrollDownPattern = R(
        @"^(scroll|scrolle|scrollen)\s+(runter|nach unten|weiter runter|weiter|ganz runter|nach ganz unten|" +
        @"tiefer|ein stück runter|ein stueck runter)$" +
        @"|^(runter|nach unten|weiter runter|tiefer)\s+(scroll|scrolle|scrollen)$");

    private static readonly Regex ScrollUpPattern = R(
        @"^(scroll|scrolle|scrollen)\s+(hoch|nach oben|etwas hoch|ganz hoch|nach ganz oben|weiter hoch)$" +
        @"|^(hoch|nach oben|etwas hoch)\s+(scroll|scrolle|scrollen)$");

    // ---- Browser / Navigation --------------------------------------------------------------
    private static readonly Regex PreviousTabPattern = R(
        @"^(vorheriger|vorherigen|vorherige|voriger|vorigen|letzter|letzten|linker|linken|zurück|zurueck)\s+tab" +
        @"(\s+(wechseln|gehen|zurück|zurueck))?$" +
        @"|^tab\s+(zurück|zurueck|vor)$" +
        @"|^(zum\s+)?(vorherigen|vorheriger|letzten|letzter)\s+tab(\s+(wechseln|gehen))?$" +
        @"|^(geh|gehe)\s+(zum\s+)?(vorherigen|vorheriger|letzten|letzter)\s+tab$");

    private static readonly Regex NextTabPattern = R(
        @"^(nächster|naechster|nächsten|naechsten|nächste|naechste|folgender|folgenden|weiterer|weiteren)\s+tab" +
        @"(\s+(wechseln|gehen))?$" +
        @"|^tab\s+(nächster|naechster|weiter|vor)$" +
        @"|^(zum\s+)?(nächsten|naechsten|nächster|naechster|folgenden)\s+tab(\s+(wechseln|gehen))?$" +
        @"|^(geh|gehe)\s+(zum\s+)?(nächsten|naechsten)\s+tab$");

    private static readonly Regex NewTabPattern = R(
        @"^(neuer|neuen|neue)\s+tab(\s+(öffnen|oeffnen|aufmachen|auf|starten))?$" +
        @"|^tab\s+(öffnen|oeffnen|neu|aufmachen)$" +
        @"|^(öffne|oeffne|öffnen|starte)\s+(neuen\s+)?tab(\s+(neu|auf))?$" +
        @"|^(mach|mache)\s+(neuen\s+)?tab\s+auf$");

    private static readonly Regex CloseTabPattern = R(
        @"^tab\s+(schließen|schliessen|zu|zumachen|weg|schließ|schlies)$" +
        @"|^(schließe|schliesse|schließen|schliessen|schließ|schlies|mach|mache)\s+tab" +
        @"(\s+(zu|schließen|schliessen|zumachen|weg))?$");

    private static readonly Regex BackPattern = R(
        @"^(zurück|zurueck)(\s+(gehen|geh|seite|blättern|blaettern))?$" +
        @"|^(geh|gehe)\s+(zurück|zurueck)$" +
        @"|^seite\s+(zurück|zurueck)$");

    private static readonly Regex ForwardPattern = R(
        @"^(vor|vorwärts|vorwaerts)(\s+(gehen|geh|seite|blättern|blaettern))?$" +
        @"|^(geh|gehe)\s+(vor|vorwärts|vorwaerts)$" +
        @"|^seite\s+(vor|vorwärts|vorwaerts)$");

    private static readonly Regex ReloadPattern = R(
        @"^(aktualisieren|aktualisiere|neu laden|neuladen|seite aktualisieren|seite neu laden|refresh)$" +
        @"|^(aktualisiere|aktualisier|lade)\s+(neu|seite neu)$" +
        @"|^seite\s+(aktualisieren|neu laden)$");

    // ---- Editieren -------------------------------------------------------------------------
    private static readonly Regex CopyPattern = R(@"^(kopieren|kopiere|kopier|copy)$");

    private static readonly Regex PastePattern = R(@"^(einfügen|einfuegen|einfüge|einfuege|füge ein|fuege ein|paste)$");

    private static readonly Regex CutPattern = R(@"^(ausschneiden|ausschneide|schneide aus|cut)$");

    private static readonly Regex UndoPattern = R(
        @"^(rückgängig|rueckgaengig|rückgaengig|undo)(\s+(machen|mach))?$" +
        @"|^(mach|mache)\s+(rückgängig|rueckgaengig)$");

    private static readonly Regex SelectAllPattern = R(
        @"^(alles markieren|alles auswählen|alles auswaehlen|markiere alles|wähle alles aus|waehle alles aus|" +
        @"select all|alles selektieren|selektiere alles)$" +
        @"|^(markieren|auswählen|auswaehlen)\s+alles$");

    // ---- System: Lautstärke ----------------------------------------------------------------
    private static readonly Regex VolumeUpPattern = R(
        @"^(lauter|volume up|volume hoch|ton lauter|ton hoch)$" +
        @"|^(mach|mache)\s+(es\s+)?lauter$" +
        @"|^lauter\s+(machen|stellen|drehen)$" +
        @"|^lautstärke\s+(hoch|rauf|lauter|erhöhen|erhoehen)$" +
        @"|^lautstaerke\s+(hoch|rauf|lauter|erhoehen)$");

    private static readonly Regex VolumeDownPattern = R(
        @"^(leiser|volume down|volume runter|ton leiser|ton runter)$" +
        @"|^(mach|mache)\s+(es\s+)?leiser$" +
        @"|^leiser\s+(machen|stellen|drehen)$" +
        @"|^lautstärke\s+(runter|leiser|reduzieren|niedriger)$" +
        @"|^lautstaerke\s+(runter|leiser|reduzieren)$");

    private static readonly Regex MutePattern = R(
        @"^(stumm|mute|ton aus|ton stumm|stumm schalten|schalte stumm|mach stumm|mache stumm|alles stumm|" +
        @"stummgeschaltet)$");

    public static InstantCommandResult Match(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return InstantCommandResult.NoMatch;
        }

        var text = Normalize(command);
        if (text.Length == 0)
        {
            return InstantCommandResult.NoMatch;
        }

        if (CancelPattern.IsMatch(text))
        {
            return InstantCommandResult.Cancel;
        }

        if (ScrollDownPattern.IsMatch(text))
        {
            return InstantCommandResult.Run(new ScrollAction(ScrollDirection.Down, ScrollAmount(text)));
        }

        if (ScrollUpPattern.IsMatch(text))
        {
            return InstantCommandResult.Run(new ScrollAction(ScrollDirection.Up, ScrollAmount(text)));
        }

        // Previous/next tab are checked before "zurück"/"vor".
        if (PreviousTabPattern.IsMatch(text)) return Hotkey("Ctrl+Shift+Tab");
        if (NextTabPattern.IsMatch(text)) return Hotkey("Ctrl+Tab");
        if (NewTabPattern.IsMatch(text)) return Hotkey("Ctrl+T");
        if (CloseTabPattern.IsMatch(text)) return Hotkey("Ctrl+W");
        if (BackPattern.IsMatch(text)) return Hotkey("Alt+Left");
        if (ForwardPattern.IsMatch(text)) return Hotkey("Alt+Right");
        if (ReloadPattern.IsMatch(text)) return Hotkey("F5");

        if (CopyPattern.IsMatch(text)) return Hotkey("Ctrl+C");
        if (PastePattern.IsMatch(text)) return Hotkey("Ctrl+V");
        if (CutPattern.IsMatch(text)) return Hotkey("Ctrl+X");
        if (UndoPattern.IsMatch(text)) return Hotkey("Ctrl+Z");
        if (SelectAllPattern.IsMatch(text)) return Hotkey("Ctrl+A");

        if (VolumeUpPattern.IsMatch(text)) return InstantCommandResult.Run(new VolumeAction(VolumeCommand.Up));
        if (VolumeDownPattern.IsMatch(text)) return InstantCommandResult.Run(new VolumeAction(VolumeCommand.Down));
        if (MutePattern.IsMatch(text)) return InstantCommandResult.Run(new VolumeAction(VolumeCommand.Mute));

        return InstantCommandResult.NoMatch;
    }

    internal static string Normalize(string command)
    {
        var builder = new StringBuilder(command.Length);
        foreach (var ch in command.ToLowerInvariant())
        {
            builder.Append(char.IsLetterOrDigit(ch) ? ch : ' ');
        }

        var tokens = builder.ToString()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(token => !Fillers.Contains(token));
        return string.Join(' ', tokens);
    }

    private static int ScrollAmount(string text)
    {
        if (text.Contains("ganz", StringComparison.Ordinal))
        {
            return 10;
        }

        if (text.Contains("etwas", StringComparison.Ordinal) ||
            text.Contains("stück", StringComparison.Ordinal) ||
            text.Contains("stueck", StringComparison.Ordinal))
        {
            return 3;
        }

        return 5;
    }

    private static InstantCommandResult Hotkey(string keys) => InstantCommandResult.Run(new HotkeyAction(keys));

    private static Regex R(string pattern) => new(pattern, RegexOptions.CultureInvariant | RegexOptions.Compiled);
}
