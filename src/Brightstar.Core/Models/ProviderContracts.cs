namespace Brightstar.Core.Models;

/// <summary>A JPEG image passed to a multimodal model provider.</summary>
public sealed record ModelImage(byte[] JpegBytes, string MediaType, int Width, int Height);

/// <summary>Provider-neutral model request. Model providers are replaceable behind <see cref="IModelProvider"/>.</summary>
public sealed record ModelRequest(
    string SystemPrompt,
    string UserPrompt,
    IReadOnlyList<ModelImage>? Images = null,
    IReadOnlyList<UiElementInfo>? UiElements = null);

/// <summary>Provider-neutral model response.</summary>
public sealed record ModelResponse(string Text, string? FinishReason = null);

/// <summary>Abstraction for any language / multimodal model (Gemini, a local model, or a mock).</summary>
public interface IModelProvider
{
    string ProviderName { get; }

    Task<ModelResponse> GenerateAsync(ModelRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Result of a speech-to-text transcription.</summary>
public sealed record TranscriptionResult(string Text, string Language, double? Confidence = null);

/// <summary>Abstraction for speech-to-text engines.</summary>
public interface ISpeechToTextService
{
    string ProviderName { get; }

    Task<TranscriptionResult> TranscribeAsync(
        ReadOnlyMemory<byte> pcm16Audio,
        int sampleRate,
        string language = "de",
        CancellationToken cancellationToken = default);
}

/// <summary>Source of normalized (0..1) audio amplitude for the wave visualizer.</summary>
public interface IAudioLevelSource
{
    string SourceName { get; }

    /// <summary>True for synthetic test amplitude, false for a real microphone.</summary>
    bool IsMock { get; }

    /// <summary>Returns the current normalized level between 0 and 1.</summary>
    float GetLevel(double timeSeconds);
}
