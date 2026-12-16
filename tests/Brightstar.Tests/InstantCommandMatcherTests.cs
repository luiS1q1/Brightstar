using Brightstar.Core.Actions;
using Brightstar.Core.Orchestration;
using Xunit;

namespace Brightstar.Tests;

public sealed class InstantCommandMatcherTests
{
    [Theory]
    [InlineData("scroll runter", ScrollDirection.Down, 5)]
    [InlineData("Scrolle bitte mal nach unten!", ScrollDirection.Down, 5)]
    [InlineData("weiter runter scrollen", ScrollDirection.Down, 5)]
    [InlineData("scroll ganz runter", ScrollDirection.Down, 10)]
    [InlineData("scrolle hoch", ScrollDirection.Up, 5)]
    [InlineData("Bitte nach oben scrollen.", ScrollDirection.Up, 5)]
    [InlineData("scrolle etwas hoch", ScrollDirection.Up, 3)]
    [InlineData("scroll mal nach oben", ScrollDirection.Up, 5)]
    public void Match_ScrollCommands(string command, ScrollDirection direction, int amount)
    {
        var result = InstantCommandMatcher.Match(command);

        Assert.Equal(InstantCommandKind.Actions, result.Kind);
        var scroll = Assert.IsType<ScrollAction>(Assert.Single(result.Actions));
        Assert.Equal(direction, scroll.Direction);
        Assert.Equal(amount, scroll.Amount);
    }

    [Theory]
    [InlineData("neuer tab", "Ctrl+T")]
    [InlineData("Bitte neuen Tab öffnen", "Ctrl+T")]
    [InlineData("Mach mal einen neuen Tab auf!", "Ctrl+T")]
    [InlineData("tab schließen", "Ctrl+W")]
    [InlineData("Schließe den Tab", "Ctrl+W")]
    [InlineData("Mach den Tab zu", "Ctrl+W")]
    [InlineData("nächster tab", "Ctrl+Tab")]
    [InlineData("nächsten Tab wechseln", "Ctrl+Tab")]
    [InlineData("vorheriger tab", "Ctrl+Shift+Tab")]
    [InlineData("zum vorherigen Tab", "Ctrl+Shift+Tab")]
    [InlineData("zurück", "Alt+Left")]
    [InlineData("Geh bitte zurück", "Alt+Left")]
    [InlineData("eine Seite zurück", "Alt+Left")]
    [InlineData("vor", "Alt+Right")]
    [InlineData("vorwärts", "Alt+Right")]
    [InlineData("aktualisieren", "F5")]
    [InlineData("neu laden", "F5")]
    [InlineData("Lade die Seite neu!", "F5")]
    [InlineData("kopieren", "Ctrl+C")]
    [InlineData("einfügen", "Ctrl+V")]
    [InlineData("füge ein", "Ctrl+V")]
    [InlineData("ausschneiden", "Ctrl+X")]
    [InlineData("rückgängig", "Ctrl+Z")]
    [InlineData("Mach das rückgängig bitte", "Ctrl+Z")]
    [InlineData("alles markieren", "Ctrl+A")]
    public void Match_HotkeyCommands(string command, string expectedKeys)
    {
        var result = InstantCommandMatcher.Match(command);

        Assert.Equal(InstantCommandKind.Actions, result.Kind);
        Assert.Equal(new HotkeyAction(expectedKeys), Assert.Single(result.Actions));
    }

    [Theory]
    [InlineData("lauter", VolumeCommand.Up)]
    [InlineData("Mach bitte lauter", VolumeCommand.Up)]
    [InlineData("leiser", VolumeCommand.Down)]
    [InlineData("Ton leiser", VolumeCommand.Down)]
    [InlineData("stumm", VolumeCommand.Mute)]
    [InlineData("Stumm schalten!", VolumeCommand.Mute)]
    public void Match_VolumeCommands(string command, VolumeCommand expected)
    {
        var result = InstantCommandMatcher.Match(command);

        Assert.Equal(InstantCommandKind.Actions, result.Kind);
        Assert.Equal(new VolumeAction(expected), Assert.Single(result.Actions));
    }

    [Theory]
    [InlineData("stopp")]
    [InlineData("Stop!")]
    [InlineData("Bitte abbrechen!")]
    [InlineData("Abbrechen")]
    [InlineData("hör auf")]
    [InlineData("Brich das ab")]
    public void Match_CancelCommands(string command)
    {
        var result = InstantCommandMatcher.Match(command);

        Assert.Equal(InstantCommandKind.Cancel, result.Kind);
        Assert.True(result.IsCancel);
        Assert.True(result.Matched);
        Assert.Empty(result.Actions);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Öffne die Einstellungen und ändere die Sprache")]
    [InlineData("Wie spät ist es?")]
    [InlineData("Klicke auf Speichern")]
    [InlineData("Schreibe eine E-Mail an den Chef")]
    public void Match_UnknownCommands_ReturnNoMatch(string? command)
    {
        var result = InstantCommandMatcher.Match(command);

        Assert.Equal(InstantCommandKind.None, result.Kind);
        Assert.False(result.Matched);
        Assert.False(result.IsCancel);
        Assert.Empty(result.Actions);
    }
}
