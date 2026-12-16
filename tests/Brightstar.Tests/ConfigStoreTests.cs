using Brightstar.Core.Configuration;
using Xunit;

namespace Brightstar.Tests;

public sealed class ConfigStoreTests : IDisposable
{
    private readonly string _tempDirectory;

    public ConfigStoreTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), "brightstar-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDirectory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
        catch
        {
            // Best effort cleanup in temp.
        }
    }

    private string ConfigPath => Path.Combine(_tempDirectory, "nested", "config.json");

    [Fact]
    public void Load_CreatesDefaultConfigOnFirstRun()
    {
        var store = new ConfigStore(ConfigPath);
        var config = store.Load();

        Assert.Equal(BrightstarConfig.DefaultCommandHotkey, config.CommandHotkey);
        Assert.Equal(BrightstarConfig.DefaultPushToTalkHotkey, config.PushToTalkHotkey);
        Assert.Equal(BrightstarConfig.DefaultTextDisplayDurationMs, config.TextDisplayDurationMs);
        Assert.Equal(BrightstarConfig.DefaultMaxCaptureEdge, config.MaxCaptureEdge);
        Assert.Equal(BrightstarConfig.DefaultJpegQuality, config.JpegQuality);
        Assert.Null(config.GeminiApiKey);
        Assert.True(File.Exists(ConfigPath));
    }

    [Fact]
    public void SaveAndLoad_RoundTripAllValues()
    {
        var store = new ConfigStore(ConfigPath);
        var config = new BrightstarConfig
        {
            GeminiApiKey = "  test-key-123  ",
            CommandHotkey = "ctrl + alt + k",
            PushToTalkHotkey = "Shift+F9",
            TextDisplayDurationMs = 3400,
            MaxCaptureEdge = 1600,
            JpegQuality = 82
        };

        store.Save(config);
        var loaded = new ConfigStore(ConfigPath).Load();

        Assert.Equal("test-key-123", loaded.GeminiApiKey);
        Assert.Equal("Ctrl+Alt+K", loaded.CommandHotkey);
        Assert.Equal("Shift+F9", loaded.PushToTalkHotkey);
        Assert.Equal(3400, loaded.TextDisplayDurationMs);
        Assert.Equal(1600, loaded.MaxCaptureEdge);
        Assert.Equal(82, loaded.JpegQuality);
    }

    [Fact]
    public void ConfigJson_UsesCamelCaseAndContainsNoUnexpectedSecrets()
    {
        var store = new ConfigStore(ConfigPath);
        store.Save(new BrightstarConfig { GeminiApiKey = "secret-value" });

        var json = File.ReadAllText(ConfigPath);
        Assert.Contains("\"geminiApiKey\": \"secret-value\"", json);
        Assert.Contains("\"commandHotkey\": \"Ctrl+Shift+Space\"", json);
        Assert.DoesNotContain("GEMINI_API_KEY", json);
    }

    [Fact]
    public void Normalize_ClampsRangesAndRepairsInvalidHotkeys()
    {
        var config = new BrightstarConfig
        {
            CommandHotkey = "NotAKey",
            PushToTalkHotkey = "Ctrl+",
            TextDisplayDurationMs = 99_000,
            MaxCaptureEdge = 5,
            JpegQuality = 1,
            GeminiApiKey = "   "
        };

        config.Normalize();

        Assert.Equal(BrightstarConfig.DefaultCommandHotkey, config.CommandHotkey);
        Assert.Equal(BrightstarConfig.DefaultPushToTalkHotkey, config.PushToTalkHotkey);
        Assert.Equal(BrightstarConfig.MaxTextDisplayDurationMs, config.TextDisplayDurationMs);
        Assert.Equal(320, config.MaxCaptureEdge);
        Assert.Equal(30, config.JpegQuality);
        Assert.Null(config.GeminiApiKey);
    }

    [Fact]
    public void Load_CorruptJson_FallsBackToDefaultsAndReportsError()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        File.WriteAllText(ConfigPath, "{ this is not json");

        var store = new ConfigStore(ConfigPath);
        var config = store.Load();

        Assert.Equal(BrightstarConfig.DefaultCommandHotkey, config.CommandHotkey);
        Assert.NotNull(store.LastError);
    }

    [Fact]
    public void ResolveGeminiApiKey_PrefersEnvironmentVariable_ThenConfigFallback()
    {
        var config = new BrightstarConfig { GeminiApiKey = "config-key" };
        var store = new ConfigStore(ConfigPath);
        var previous = Environment.GetEnvironmentVariable(ConfigStore.GeminiApiKeyEnvironmentVariable);

        try
        {
            Environment.SetEnvironmentVariable(ConfigStore.GeminiApiKeyEnvironmentVariable, null);
            Assert.Equal("config-key", store.ResolveGeminiApiKey(config));
            Assert.False(ConfigStore.IsGeminiApiKeySetInEnvironment());

            Environment.SetEnvironmentVariable(ConfigStore.GeminiApiKeyEnvironmentVariable, "  env-key  ");
            Assert.Equal("env-key", store.ResolveGeminiApiKey(config));
            Assert.True(ConfigStore.IsGeminiApiKeySetInEnvironment());

            Environment.SetEnvironmentVariable(ConfigStore.GeminiApiKeyEnvironmentVariable, "   ");
            Assert.Equal("config-key", store.ResolveGeminiApiKey(config));
        }
        finally
        {
            Environment.SetEnvironmentVariable(ConfigStore.GeminiApiKeyEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void ResolveGeminiApiKey_ReturnsNullWhenNeitherSourceIsSet()
    {
        var previous = Environment.GetEnvironmentVariable(ConfigStore.GeminiApiKeyEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(ConfigStore.GeminiApiKeyEnvironmentVariable, null);
            var store = new ConfigStore(ConfigPath);
            Assert.Null(store.ResolveGeminiApiKey(new BrightstarConfig()));
        }
        finally
        {
            Environment.SetEnvironmentVariable(ConfigStore.GeminiApiKeyEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void Milestone2Defaults_AreSet()
    {
        var config = new BrightstarConfig();

        Assert.Equal("gemini-4-hydrogen", config.GrounderModel);
        Assert.Equal("gemini-decision-2", config.DecisionModel);
        Assert.Equal("gemini-3.5-flash-lite", config.FastModel);
        Assert.True(config.VerifyVisualClicks);
        Assert.False(config.DebugClickLog);
    }

    [Fact]
    public void Normalize_RepairsModelIdsAndKeepsCustomValues()
    {
        var config = new BrightstarConfig
        {
            GrounderModel = "  models/custom-grounder  ",
            DecisionModel = "   ",
            FastModel = "custom-fast",
            VerifyVisualClicks = false,
            DebugClickLog = true
        };

        config.Normalize();

        Assert.Equal("custom-grounder", config.GrounderModel);
        Assert.Equal(BrightstarConfig.DefaultDecisionModel, config.DecisionModel);
        Assert.Equal("custom-fast", config.FastModel);
        Assert.False(config.VerifyVisualClicks);
        Assert.True(config.DebugClickLog);
    }

    [Fact]
    public void Milestone4Defaults_AreSet()
    {
        var config = new BrightstarConfig();

        Assert.Equal(BrightstarConfig.GetDefaultEagerSplitterModelDir(), config.EagerSplitterModelDir);
        Assert.Equal(BrightstarConfig.GetDefaultSttModelDir(), config.SttModelDir);
        Assert.True(config.EnableEagerExecution);
        Assert.Equal(0.85f, config.EagerEmitThreshold);
        Assert.Equal(2, config.EagerStabilityCount);
        Assert.EndsWith(Path.Combine("Brightstar", "models", "eager-splitter"), config.EagerSplitterModelDir);
        Assert.EndsWith(Path.Combine("Brightstar", "models", "stt-de"), config.SttModelDir);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsMilestone4Values()
    {
        var store = new ConfigStore(ConfigPath);
        var config = new BrightstarConfig
        {
            EagerSplitterModelDir = "  D:\\BrightstarModels\\eager  ",
            SttModelDir = "D:\\BrightstarModels\\stt",
            EnableEagerExecution = false,
            EagerEmitThreshold = 0.91f,
            EagerStabilityCount = 3
        };

        store.Save(config);
        var loaded = new ConfigStore(ConfigPath).Load();

        Assert.Equal("D:\\BrightstarModels\\eager", loaded.EagerSplitterModelDir);
        Assert.Equal("D:\\BrightstarModels\\stt", loaded.SttModelDir);
        Assert.False(loaded.EnableEagerExecution);
        Assert.Equal(0.91f, loaded.EagerEmitThreshold);
        Assert.Equal(3, loaded.EagerStabilityCount);

        var json = File.ReadAllText(ConfigPath);
        Assert.Contains("\"enableEagerExecution\": false", json);
        Assert.Contains("\"eagerEmitThreshold\": 0.91", json);
        Assert.Contains("\"eagerStabilityCount\": 3", json);
    }

    [Fact]
    public void Normalize_ClampsMilestone4ValuesAndRepairsEmptyDirs()
    {
        var config = new BrightstarConfig
        {
            EagerSplitterModelDir = "   ",
            SttModelDir = "",
            EagerEmitThreshold = 2.5f,
            EagerStabilityCount = 0
        };

        config.Normalize();

        Assert.Equal(BrightstarConfig.GetDefaultEagerSplitterModelDir(), config.EagerSplitterModelDir);
        Assert.Equal(BrightstarConfig.GetDefaultSttModelDir(), config.SttModelDir);
        Assert.Equal(1f, config.EagerEmitThreshold);
        Assert.Equal(1, config.EagerStabilityCount);

        config.EagerEmitThreshold = -0.5f;
        config.EagerStabilityCount = 99;
        config.Normalize();

        Assert.Equal(0f, config.EagerEmitThreshold);
        Assert.Equal(10, config.EagerStabilityCount);
    }

    [Fact]
    public void Milestone3Defaults_AreSet()
    {
        var config = new BrightstarConfig();

        Assert.Equal("gemini-decision-2", config.RouterModel);
        Assert.Equal("gemini-3.5-flash-lite", config.FastModel);
        Assert.Equal("gemini-4-hydrogen", config.SlowModel);
        Assert.Equal(12, config.MaxSlowBrainSteps);
        Assert.Equal("gemini-decision-2", BrightstarConfig.DefaultRouterModel);
        Assert.Equal("gemini-3.5-flash-lite", BrightstarConfig.DefaultFastModel);
        Assert.Equal("gemini-4-hydrogen", BrightstarConfig.DefaultSlowModel);
        Assert.Equal(12, BrightstarConfig.DefaultMaxSlowBrainSteps);
    }

    [Fact]
    public void Normalize_RepairsOrchestrationModelIdsAndClampsSlowSteps()
    {
        var config = new BrightstarConfig
        {
            RouterModel = "  models/custom-router  ",
            SlowModel = "   ",
            FastModel = "models/gemini-3.8-flash",
            MaxSlowBrainSteps = 999
        };

        config.Normalize();

        Assert.Equal("custom-router", config.RouterModel);
        Assert.Equal(BrightstarConfig.DefaultSlowModel, config.SlowModel);
        Assert.Equal("gemini-3.8-flash", config.FastModel);
        Assert.Equal(BrightstarConfig.MaxMaxSlowBrainSteps, config.MaxSlowBrainSteps);

        config.MaxSlowBrainSteps = 0;
        config.Normalize();
        Assert.Equal(BrightstarConfig.MinMaxSlowBrainSteps, config.MaxSlowBrainSteps);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsMilestone3Fields()
    {
        var store = new ConfigStore(ConfigPath);
        store.Save(new BrightstarConfig
        {
            RouterModel = "my-router",
            FastModel = "my-fast",
            SlowModel = "my-slow",
            MaxSlowBrainSteps = 7
        });

        var loaded = new ConfigStore(ConfigPath).Load();

        Assert.Equal("my-router", loaded.RouterModel);
        Assert.Equal("my-fast", loaded.FastModel);
        Assert.Equal("my-slow", loaded.SlowModel);
        Assert.Equal(7, loaded.MaxSlowBrainSteps);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsMilestone2Fields()
    {
        var store = new ConfigStore(ConfigPath);
        store.Save(new BrightstarConfig
        {
            GrounderModel = "my-grounder",
            DecisionModel = "my-decision",
            FastModel = "my-fast",
            VerifyVisualClicks = false,
            DebugClickLog = true
        });

        var loaded = new ConfigStore(ConfigPath).Load();

        Assert.Equal("my-grounder", loaded.GrounderModel);
        Assert.Equal("my-decision", loaded.DecisionModel);
        Assert.Equal("my-fast", loaded.FastModel);
        Assert.False(loaded.VerifyVisualClicks);
        Assert.True(loaded.DebugClickLog);
    }
}
