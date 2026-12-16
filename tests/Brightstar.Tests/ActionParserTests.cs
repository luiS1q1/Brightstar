using Brightstar.Core.Actions;
using Xunit;

namespace Brightstar.Tests;

public sealed class ActionParserTests
{
    [Fact]
    public void Parse_AllActionTypes_FromJsonArray()
    {
        var json = """
            [
              {"click_id": {"id": 3, "label": "Speichern"}},
              {"click_target": {"description": "Weiter-Button", "x": 500, "y": 250}},
              {"double_click": {"description": "Datei"}},
              {"right_click": {"id": 4}},
              {"type_text": {"text": "Hallo Welt", "submit": true}},
              {"hotkey": {"keys": "ctrl+l"}},
              {"scroll": {"direction": "down", "amount": 3}},
              {"wait": {"ms": 250}},
              {"say": {"text": "Einen Moment…"}},
              {"done": {"summary": "Fertig."}}
            ]
            """;

        var actions = ActionParser.Parse(json);

        Assert.Equal(10, actions.Count);
        Assert.Equal(new ClickIdAction(3, "Speichern"), actions[0]);
        Assert.Equal(new ClickTargetAction("Weiter-Button", 500, 250), actions[1]);
        Assert.Equal(new DoubleClickAction(Description: "Datei"), actions[2]);
        Assert.Equal(new RightClickAction(4), actions[3]);
        Assert.Equal(new TypeTextAction("Hallo Welt", true), actions[4]);
        Assert.Equal(new HotkeyAction("Ctrl+L"), actions[5]);
        Assert.Equal(new ScrollAction(ScrollDirection.Down, 3), actions[6]);
        Assert.Equal(new WaitAction(250), actions[7]);
        Assert.Equal(new SayAction("Einen Moment…"), actions[8]);
        Assert.Equal(new DoneAction("Fertig."), actions[9]);
    }

    [Fact]
    public void Parse_SingleActionObject()
    {
        var actions = ActionParser.Parse("""{"click_id":{"id":1}}""");
        var action = Assert.Single(actions);
        Assert.Equal(new ClickIdAction(1), action);
    }

    [Fact]
    public void Parse_ActionsWrapper()
    {
        var actions = ActionParser.Parse("""{"actions":[{"type_text":{"text":"a"}},{"done":{}}]}""");
        Assert.Equal(2, actions.Count);
        Assert.Equal(new TypeTextAction("a", false), actions[0]);
        Assert.Equal(new DoneAction(), actions[1]);
    }

    [Theory]
    [InlineData("```json\n{\"click_id\":{\"id\":2}}\n```")]
    [InlineData("Hier ist der Plan:\n```json\n[{\"click_id\":{\"id\":2}}]\n```\nViel Erfolg!")]
    [InlineData("```\n{\"actions\":[{\"click_id\":{\"id\":2}}]}\n```")]
    [InlineData("Ich klicke jetzt: {\"actions\":[{\"click_id\":{\"id\":2}}]} – fertig.")]
    public void Parse_StripsCodeFencesAndSurroundingProse(string text)
    {
        var actions = ActionParser.Parse(text);
        var action = Assert.Single(actions);
        Assert.Equal(new ClickIdAction(2), action);
    }

    [Fact]
    public void Parse_HandlesBracesAndQuotesInsideStringValues()
    {
        var actions = ActionParser.Parse(
            "Prosa {nicht json} davor\n" +
            "```json\n" +
            "{\"type_text\":{\"text\":\"a } b { c \\\"quoted\\\"\"}}\n" +
            "```");
        var action = Assert.Single(actions);
        Assert.Equal(new TypeTextAction("a } b { c \"quoted\"", false), action);
    }

    [Fact]
    public void Parse_MultipleActionKeysInOneObject()
    {
        var actions = ActionParser.Parse("""{"say":{"text":"Los"},"click_id":{"id":1}}""");
        Assert.Equal(2, actions.Count);
        Assert.IsType<SayAction>(actions[0]);
        Assert.IsType<ClickIdAction>(actions[1]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Kein JSON vorhanden.")]
    public void TryParse_NoJson_ReturnsFalseWithError(string text)
    {
        Assert.False(ActionParser.TryParse(text, out _, out var error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("{ kein json")]
    [InlineData("{\"click_id\":{}}")]
    [InlineData("{\"click_id\":{\"id\":0}}")]
    [InlineData("{\"click_target\":{\"description\":\"x\",\"x\":500}}")]
    [InlineData("{\"click_target\":{\"description\":\"x\",\"x\":1001,\"y\":10}}")]
    [InlineData("{\"double_click\":{}}")]
    [InlineData("{\"right_click\":{}}")]
    [InlineData("{\"hotkey\":{\"keys\":\"KeinHotkey\"}}")]
    [InlineData("{\"scroll\":{\"direction\":\"diagonal\",\"amount\":2}}")]
    [InlineData("{\"scroll\":{\"direction\":\"down\",\"amount\":0}}")]
    [InlineData("{\"wait\":{\"ms\":-1}}")]
    [InlineData("{\"say\":{\"text\":\"   \"}}")]
    [InlineData("{\"unbekannt\":{}}")]
    public void Parse_InvalidAction_ThrowsActionParseException(string json)
    {
        Assert.Throws<ActionParseException>(() => ActionParser.Parse(json));
    }

    [Fact]
    public void TryParse_InvalidAction_ReturnsFalseWithError()
    {
        Assert.False(ActionParser.TryParse("""{"click_id":{"id":0}}""", out _, out var error));
        Assert.Contains("id", error);
    }

    [Fact]
    public void Parse_TypeTextAllowsEmptyTextWithSubmit()
    {
        var actions = ActionParser.Parse("""{"type_text":{"text":"","submit":true}}""");
        Assert.Equal(new TypeTextAction("", true), Assert.Single(actions));
    }

    [Fact]
    public void Parse_VolumeActionAndBareFunctionKey()
    {
        var actions = ActionParser.Parse("""[{"volume":{"command":"up"}},{"hotkey":{"keys":"F5"}}]""");

        Assert.Equal(2, actions.Count);
        Assert.Equal(new VolumeAction(VolumeCommand.Up), actions[0]);
        Assert.Equal(new HotkeyAction("F5"), actions[1]);
    }

    [Theory]
    [InlineData("{\"volume\":{\"command\":\"diagonal\"}}")]
    [InlineData("{\"volume\":{}}")]
    [InlineData("{\"hotkey\":{\"keys\":\"Space\"}}")]
    [InlineData("{\"hotkey\":{\"keys\":\"A\"}}")]
    public void Parse_InvalidVolumeOrBareKey_ThrowsActionParseException(string json)
    {
        Assert.Throws<ActionParseException>(() => ActionParser.Parse(json));
    }

    [Fact]
    public void Parse_AcceptsIntegralNumbersWrittenAsDoubles()
    {
        var actions = ActionParser.Parse("""{"click_target":{"description":"x","x":500.0,"y":250.0}}""");
        Assert.Equal(new ClickTargetAction("x", 500, 250), Assert.Single(actions));
    }
}
