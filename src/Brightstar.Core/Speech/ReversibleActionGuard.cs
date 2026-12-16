using System.Text.RegularExpressions;
using Brightstar.Core.Orchestration;

namespace Brightstar.Core.Speech;

/// <summary>
/// Guards eager execution while the user is still speaking. Only safe, reversible commands
/// (open/switch app, open URL/tab, volume, window size, scrolling, editing hotkeys) are allowed;
/// destructive verbs always wait for the final transcript.
/// </summary>
public static class ReversibleActionGuard
{
    private static readonly string[] DestructiveStems =
    {
        "lösch", "loesch", "entfern", "send", "schick", "kauf", "bezahl",
        "herunterfahr", "beend", "abschick", "bestell", "überweis", "ueberweis",
        "formatier", "deinstallier", "installier", "verschieb", "umbenenn", "überschreib", "ueberschreib"
    };

    private static readonly Regex SafeAllowPattern = new(
        @"^(?:bitte\s+|mal\s+|doch\s+|kurz\s+|schnell\s+)*" +
        @"(?:" +
        @"(?:öffne|oeffne|starte|besuche|zeige|aktiviere|fokussiere)\s+\S+" +
        @"|(?:wechsle|wechsel|schalte|gehe)\s+(?:zu|zum|zur)\s+\S+" +
        @"|(?:mach|mache)\s+(?:ein\s+)?(?:neues\s+)?(?:tab|fenster)\s+auf(?:\s|$)" +
        @"|(?:neuer|neuen|neues|neue|nächstes|nächsten|naechstes|naechsten)\s+(?:tab|fenster)(?:\s|$)" +
        @"|(?:maximiere|minimiere|vergrößere|verkleinere)(?:\s+das\s+fenster)?$" +
        @"|(?:fenster|vollbild)\s+(?:maximieren|minimieren|vergrößern|verkleinern|größer|groesser|kleiner|groß|gross|klein)" +
        @")",
        RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool IsReversible(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return false;
        }

        var normalized = string.Join(
            ' ',
            command.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (normalized.Length == 0)
        {
            return false;
        }

        // Destructive verbs always win over the allowlist.
        foreach (var stem in DestructiveStems)
        {
            if (normalized.Contains(stem, StringComparison.Ordinal))
            {
                return false;
            }
        }

        var instant = InstantCommandMatcher.Match(normalized);
        if (instant.Matched)
        {
            return !instant.IsCancel;
        }

        return SafeAllowPattern.IsMatch(normalized);
    }
}
