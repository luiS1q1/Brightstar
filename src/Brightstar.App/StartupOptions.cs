namespace Brightstar.App;

/// <summary>
/// Command-line switches: --dry-run, --ui-preview (alias --preview), --settings and
/// --exit-after (quits after the requested one-shot action finishes).
/// </summary>
public sealed record StartupOptions(bool DryRun, bool UiPreview, bool Settings, bool ExitAfterAction)
{
    public static StartupOptions Parse(IReadOnlyList<string> args)
    {
        var dryRun = false;
        var uiPreview = false;
        var settings = false;
        var exitAfterAction = false;

        foreach (var raw in args)
        {
            var arg = raw.Trim().ToLowerInvariant();
            switch (arg)
            {
                case "--dry-run":
                case "--dryrun":
                    dryRun = true;
                    break;
                case "--ui-preview":
                case "--preview":
                    uiPreview = true;
                    break;
                case "--settings":
                    settings = true;
                    break;
                case "--exit-after":
                case "--exit-after-action":
                    exitAfterAction = true;
                    break;
            }
        }

        return new StartupOptions(dryRun, uiPreview, settings, exitAfterAction);
    }
}
