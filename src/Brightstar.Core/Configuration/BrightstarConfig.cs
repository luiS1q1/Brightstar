using System.IO;

namespace Brightstar.Core.Configuration;

/// <summary>User configuration stored in %APPDATA%\Brightstar\config.json.</summary>
public sealed class BrightstarConfig
{
    public const string DefaultCommandHotkey = "Ctrl+Shift+Space";
    public const string DefaultPushToTalkHotkey = "Alt+Space";
    public const int DefaultTextDisplayDurationMs = 3600;
    public const int MinTextDisplayDurationMs = 3000;
    public const int MaxTextDisplayDurationMs = 4000;
    public const int DefaultMaxCaptureEdge = 1280;
    public const int DefaultJpegQuality = 75;
    public const string DefaultGrounderModel = "gemini-4-hydrogen";
    public const string DefaultDecisionModel = "gemini-decision-2";
    public const string DefaultRouterModel = "gemini-decision-2";
    public const string DefaultFastModel = "gemini-3.5-flash-lite";
    public const string DefaultSlowModel = "gemini-4-hydrogen";
    public const int DefaultMaxSlowBrainSteps = 12;
    public const int MinMaxSlowBrainSteps = 1;
    public const int MaxMaxSlowBrainSteps = 30;
    public const float DefaultEagerEmitThreshold = 0.85f;
    public const int DefaultEagerStabilityCount = 2;
    public const string DefaultSttModelFolderName = "stt-de";
    public const string DefaultEagerSplitterModelFolderName = "eager-splitter";

    public static string GetDefaultModelsDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Brightstar",
            "models");

    public static string GetDefaultSttModelDir() =>
        Path.Combine(GetDefaultModelsDirectory(), DefaultSttModelFolderName);

    public static string GetDefaultEagerSplitterModelDir() =>
        Path.Combine(GetDefaultModelsDirectory(), DefaultEagerSplitterModelFolderName);

    /// <summary>Optional fallback key. The GEMINI_API_KEY environment variable takes precedence.</summary>
    public string? GeminiApiKey { get; set; }

    public string CommandHotkey { get; set; } = DefaultCommandHotkey;

    public string PushToTalkHotkey { get; set; } = DefaultPushToTalkHotkey;

    /// <summary>How long a text pill stays visible before it fades to hidden (3000–4000 ms).</summary>
    public int TextDisplayDurationMs { get; set; } = DefaultTextDisplayDurationMs;

    /// <summary>Longest edge of the JPEG sent to the model (default 1280 px).</summary>
    public int MaxCaptureEdge { get; set; } = DefaultMaxCaptureEdge;

    /// <summary>JPEG quality for screen captures (default 75).</summary>
    public int JpegQuality { get; set; } = DefaultJpegQuality;

    /// <summary>Gemini model for visual grounding (stage 2 of the click engine).</summary>
    public string GrounderModel { get; set; } = DefaultGrounderModel;

    /// <summary>Gemini model for post-click verification (stage 3 of the click engine).</summary>
    public string DecisionModel { get; set; } = DefaultDecisionModel;

    /// <summary>Gemini Decisions model for the stage 1 router (fast, slow, answer_only).</summary>
    public string RouterModel { get; set; } = DefaultRouterModel;

    /// <summary>Fast Gemini model for direct actions and barge-in evaluation (reasoning off).</summary>
    public string FastModel { get; set; } = DefaultFastModel;

    /// <summary>Reasoning model for multi-step tasks (slow brain).</summary>
    public string SlowModel { get; set; } = DefaultSlowModel;

    /// <summary>Maximum number of slow-brain steps per task (1–30).</summary>
    public int MaxSlowBrainSteps { get; set; } = DefaultMaxSlowBrainSteps;

    /// <summary>Directory with the local sherpa-onnx German streaming STT model files.</summary>
    public string SttModelDir { get; set; } = GetDefaultSttModelDir();

    /// <summary>Directory with model_int8.onnx, labels.json and the WordPiece vocabulary.</summary>
    public string EagerSplitterModelDir { get; set; } = GetDefaultEagerSplitterModelDir();

    /// <summary>Allow safe, reversible commands to run while the user is still speaking (default true).</summary>
    public bool EnableEagerExecution { get; set; } = true;

    /// <summary>Minimum splitter confidence for an eager EmitPrefix trigger (0–1, default 0.85).</summary>
    public float EagerEmitThreshold { get; set; } = DefaultEagerEmitThreshold;

    /// <summary>Number of consecutive identical EmitPrefix partials before eager execution (default 2).</summary>
    public int EagerStabilityCount { get; set; } = DefaultEagerStabilityCount;

    /// <summary>Verify visual clicks with before/after screenshots (default true).</summary>
    public bool VerifyVisualClicks { get; set; } = true;

    /// <summary>Write click debug entries to %LOCALAPPDATA%\Brightstar\logs\clicks.jsonl (default false).</summary>
    public bool DebugClickLog { get; set; }

    public void Normalize()
    {
        if (!HotkeyGesture.TryParse(CommandHotkey, out _))
        {
            CommandHotkey = DefaultCommandHotkey;
        }
        else
        {
            HotkeyGesture.TryParse(CommandHotkey, out var command);
            CommandHotkey = command.ToString();
        }

        if (!HotkeyGesture.TryParse(PushToTalkHotkey, out _))
        {
            PushToTalkHotkey = DefaultPushToTalkHotkey;
        }
        else
        {
            HotkeyGesture.TryParse(PushToTalkHotkey, out var ptt);
            PushToTalkHotkey = ptt.ToString();
        }

        TextDisplayDurationMs = Math.Clamp(TextDisplayDurationMs, MinTextDisplayDurationMs, MaxTextDisplayDurationMs);
        MaxCaptureEdge = Math.Clamp(MaxCaptureEdge, 320, 4096);
        JpegQuality = Math.Clamp(JpegQuality, 30, 95);
        GeminiApiKey = string.IsNullOrWhiteSpace(GeminiApiKey) ? null : GeminiApiKey.Trim();
        GrounderModel = NormalizeModelId(GrounderModel, DefaultGrounderModel);
        DecisionModel = NormalizeModelId(DecisionModel, DefaultDecisionModel);
        RouterModel = NormalizeModelId(RouterModel, DefaultRouterModel);
        FastModel = NormalizeModelId(FastModel, DefaultFastModel);
        SlowModel = NormalizeModelId(SlowModel, DefaultSlowModel);
        MaxSlowBrainSteps = Math.Clamp(MaxSlowBrainSteps, MinMaxSlowBrainSteps, MaxMaxSlowBrainSteps);
        SttModelDir = NormalizeDirectory(SttModelDir, GetDefaultSttModelDir());
        EagerSplitterModelDir = NormalizeDirectory(EagerSplitterModelDir, GetDefaultEagerSplitterModelDir());
        EagerEmitThreshold = float.IsFinite(EagerEmitThreshold)
            ? Math.Clamp(EagerEmitThreshold, 0f, 1f)
            : DefaultEagerEmitThreshold;
        EagerStabilityCount = Math.Clamp(EagerStabilityCount, 1, 10);
    }

    private static string NormalizeDirectory(string? value, string fallback)
    {
        return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }

    private static string NormalizeModelId(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var trimmed = value.Trim();
        const string prefix = "models/";
        if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[prefix.Length..].Trim();
        }

        return trimmed.Length == 0 ? fallback : trimmed;
    }

    public BrightstarConfig Clone()
    {
        var copy = (BrightstarConfig)MemberwiseClone();
        copy.Normalize();
        return copy;
    }
}
