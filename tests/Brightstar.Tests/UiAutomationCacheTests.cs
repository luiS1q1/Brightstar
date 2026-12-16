using System.Windows;
using Brightstar.Core.Automation;
using Brightstar.Core.Models;
using Xunit;

namespace Brightstar.Tests;

public sealed class UiAutomationCacheTests
{
    [Fact]
    public void TryBuildCandidate_RejectsPasswordFirst_EvenWhenControlTypeLooksNormal()
    {
        var candidate = UiAutomationService.TryBuildCandidate(
            isPassword: true,
            controlTypeName: "ControlType.Button",
            isOffscreen: false,
            isEnabled: true,
            boundingRectangle: new Rect(10, 20, 80, 24),
            name: "Passwort",
            automationId: "pwdButton");

        Assert.Null(candidate);
    }

    [Fact]
    public void TryBuildCandidate_RejectsPasswordEvenWhenOtherPropertiesAreInvalid()
    {
        var candidate = UiAutomationService.TryBuildCandidate(
            isPassword: true,
            controlTypeName: "Text",
            isOffscreen: true,
            isEnabled: false,
            boundingRectangle: Rect.Empty,
            name: null,
            automationId: null);

        Assert.Null(candidate);
    }

    [Theory]
    [InlineData("Text", false, true, 10, 20, 80, 24)]
    [InlineData("Button", true, true, 10, 20, 80, 24)]
    [InlineData("Button", false, false, 10, 20, 80, 24)]
    [InlineData("Button", false, true, 0, 0, 0, 0)]
    [InlineData("Button", false, true, 10, 20, 0, 24)]
    [InlineData("Button", false, true, 10, 20, double.PositiveInfinity, 24)]
    public void TryBuildCandidate_RejectsNonInteractiveOffscreenDisabledAndInvalidBounds(
        string controlType,
        bool isOffscreen,
        bool isEnabled,
        double x,
        double y,
        double width,
        double height)
    {
        var candidate = UiAutomationService.TryBuildCandidate(
            isPassword: false,
            controlTypeName: controlType,
            isOffscreen: isOffscreen,
            isEnabled: isEnabled,
            boundingRectangle: new Rect(x, y, width, height),
            name: "Test",
            automationId: "test");

        Assert.Null(candidate);
    }

    [Fact]
    public void TryBuildCandidate_UsesCachedValuesAndRoundsBounds()
    {
        var candidate = UiAutomationService.TryBuildCandidate(
            isPassword: false,
            controlTypeName: "ControlType.Edit",
            isOffscreen: false,
            isEnabled: true,
            boundingRectangle: new Rect(10.4, 20.6, 80.2, 24.7),
            name: "  Name  ",
            automationId: "nameBox",
            isKeyboardFocusable: true);

        Assert.NotNull(candidate);
        Assert.Equal("Edit", candidate.ControlType);
        Assert.Equal("  Name  ", candidate.Name);
        Assert.Equal(new ScreenRect(10, 21, 80, 25), candidate.Bounds);
        Assert.True(candidate.IsKeyboardFocusable);
        Assert.Equal("nameBox", candidate.AutomationId);
        Assert.False(candidate.IsPassword);

        var filtered = UiElementFilter.Filter([candidate]);
        var element = Assert.Single(filtered);
        Assert.Equal("#1 [Edit] \"Name\" @(10,21,80,25)", element.ToPromptLine());
    }

    [Fact]
    public void HarvestBudget_Is250Milliseconds()
    {
        Assert.Equal(250, UiAutomationService.HarvestBudgetMs);
        Assert.False(UiAutomationService.IsHarvestBudgetExceeded(0));
        Assert.False(UiAutomationService.IsHarvestBudgetExceeded(249));
        Assert.True(UiAutomationService.IsHarvestBudgetExceeded(250));
        Assert.True(UiAutomationService.IsHarvestBudgetExceeded(900));
    }
}
