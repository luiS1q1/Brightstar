using Brightstar.Core.Automation;
using Brightstar.Core.Models;
using Xunit;

namespace Brightstar.Tests;

public sealed class UiElementFilterTests
{
    private static UiElementCandidate Candidate(
        string controlType,
        string name,
        int x = 10,
        int y = 20,
        int w = 80,
        int h = 24,
        bool enabled = true,
        bool offscreen = false,
        bool password = false,
        string? automationId = null)
    {
        return new UiElementCandidate(
            controlType,
            name,
            new ScreenRect(x, y, w, h),
            enabled,
            offscreen,
            password,
            IsKeyboardFocusable: false,
            automationId);
    }

    [Fact]
    public void Filter_KeepsOnlyVisibleEnabledInteractiveElements_AndNumbersThemCompact()
    {
        var candidates = new[]
        {
            Candidate("ControlType.Button", "Speichern", 10, 20, 80, 24),
            Candidate("ControlType.Edit", "Name", 100, 20, 120, 24),
            Candidate("ControlType.Text", "Nur Text"),
            Candidate("ControlType.Button", "Ausgeblendet", offscreen: true),
            Candidate("ControlType.Button", "Deaktiviert", enabled: false),
            Candidate("ControlType.Button", "Nullgröße", w: 0, h: 0),
            Candidate("ControlType.CheckBox", "", automationId: "chkAgree"),
            Candidate("ControlType.Hyperlink", "   ")
        };

        var result = UiElementFilter.Filter(candidates);

        Assert.Equal(4, result.Count);
        Assert.Equal("#1 [Button] \"Speichern\" @(10,20,80,24)", result[0].ToPromptLine());
        Assert.Equal("#2 [Edit] \"Name\" @(100,20,120,24)", result[1].ToPromptLine());
        Assert.Equal("#3 [CheckBox] \"chkAgree\" @(10,20,80,24)", result[2].ToPromptLine());
        Assert.Equal("#4 [Hyperlink] \"(ohne Name)\" @(10,20,80,24)", result[3].ToPromptLine());
        Assert.Equal([1, 2, 3, 4], result.Select(item => item.Index).ToArray());
    }

    [Fact]
    public void Filter_StrictlyExcludesPasswordFields_EvenWhenControlTypeLooksNormal()
    {
        var candidates = new[]
        {
            Candidate("Edit", "Passwort", password: true),
            Candidate("Button", "Als Passwort markiert", password: true),
            Candidate("PasswordEdit", "Passwortfeld ohne Flag"),
            Candidate("ControlType.PasswordBox", "Passwortbox"),
            Candidate("Edit", "Sichtbarer Name")
        };

        var result = UiElementFilter.Filter(candidates);

        var only = Assert.Single(result);
        Assert.Equal("Sichtbarer Name", only.Name);
        Assert.Equal("Edit", only.ControlType);
    }

    [Fact]
    public void ShouldInclude_RejectsEveryPasswordCandidateRegardlessOfOtherProperties()
    {
        var password = Candidate("Button", "Speichern", password: true);
        Assert.False(UiElementFilter.ShouldInclude(password));
    }

    [Fact]
    public void Filter_RespectsMaximumCountAfterFiltering()
    {
        var candidates = new[]
        {
            Candidate("Button", "Eins"),
            Candidate("Button", "Ausgeblendet", offscreen: true),
            Candidate("Button", "Zwei"),
            Candidate("Button", "Drei"),
            Candidate("Edit", "Vier")
        };

        var result = UiElementFilter.Filter(candidates, maxElements: 3);

        Assert.Equal(3, result.Count);
        Assert.Equal(["Eins", "Zwei", "Drei"], result.Select(item => item.Name).ToArray());
        Assert.Equal([1, 2, 3], result.Select(item => item.Index).ToArray());
    }

    [Fact]
    public void PromptLine_EscapesQuotesAndLineBreaks()
    {
        var element = new UiElementInfo(
            3,
            "Button",
            "Speichern\"\njetzt\r\nbitte",
            new ScreenRect(5, 6, 70, 30));

        Assert.Equal("#3 [Button] \"Speichern' jetzt bitte\" @(5,6,70,30)", element.ToPromptLine());
    }

    [Fact]
    public void PromptLine_UsesInvariantNumberFormatting()
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            var element = new UiElementInfo(12, "Edit", "Betrag", new ScreenRect(-100, 200, 1234, 56));
            Assert.Equal("#12 [Edit] \"Betrag\" @(-100,200,1234,56)", element.ToPromptLine());
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("ControlType.Button", "Button")]
    [InlineData("button", "button")]
    [InlineData("Edit", "Edit")]
    [InlineData("", "Unknown")]
    [InlineData(null, "Unknown")]
    public void NormalizeControlType_StripsUiaPrefix(string? input, string expected)
    {
        Assert.Equal(expected, UiElementFilter.NormalizeControlType(input));
    }

    [Fact]
    public void Filter_EmptyCandidatesOrZeroLimit_ReturnsEmptyList()
    {
        Assert.Empty(UiElementFilter.Filter([]));
        Assert.Empty(UiElementFilter.Filter([Candidate("Button", "Speichern")], maxElements: 0));
    }
}
