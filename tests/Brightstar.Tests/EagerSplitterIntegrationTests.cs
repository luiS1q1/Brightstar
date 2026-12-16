using Brightstar.Core.Configuration;
using Brightstar.Core.Speech;
using Xunit;

namespace Brightstar.Tests;

/// <summary>
/// Optional integration tests against the real 134 MB ONNX model in
/// %LOCALAPPDATA%\Brightstar\models\eager-splitter\. They pass without assertion when the model
/// is not installed, so CI and fresh checkouts stay green.
/// </summary>
public sealed class EagerSplitterIntegrationTests
{
    private static string DefaultModelDirectory => BrightstarConfig.GetDefaultEagerSplitterModelDir();

    private static bool ModelInstalled =>
        File.Exists(Path.Combine(DefaultModelDirectory, OnnxEagerCommandSplitter.ModelFileName));

    [Fact]
    public void RealModel_IsAvailable_AndSeparatesCommandFromRemainder()
    {
        if (!ModelInstalled)
        {
            return;
        }

        using var splitter = new OnnxEagerCommandSplitter(DefaultModelDirectory);
        Assert.True(splitter.IsAvailable, splitter.UnavailableReason);

        var split = splitter.Decide("Öffne Chrome und dann scrolle runter");
        Assert.Equal(EagerGate.EmitPrefix, split.Gate);
        Assert.True(split.Confidence >= 0.85f, $"Confidence={split.Confidence}");
        Assert.Equal("öffne chrome", split.Cmd1Text);
        Assert.Equal("und dann scrolle runter", split.RemainderText);

        // Clause 2 must never leak into CMD1 even for destructive commands.
        var destructive = splitter.Decide("Lösche die Datei und dann öffne Chrome");
        Assert.Equal("lösche die datei", destructive.Cmd1Text);
        Assert.Equal("und dann öffne chrome", destructive.RemainderText);

        var final = splitter.Decide("Öffne Chrome");
        Assert.Equal(EagerGate.CommitFinal, final.Gate);
        Assert.Equal("öffne chrome", final.Cmd1Text);
        Assert.Equal(string.Empty, final.RemainderText);
    }
}
