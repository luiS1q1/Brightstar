namespace Brightstar.Core.Models;

/// <summary>Offline model provider for Milestone 1, tests and dry runs.</summary>
public sealed class MockModelProvider : IModelProvider
{
    public string ProviderName => "Mock";

    public Task<ModelResponse> GenerateAsync(ModelRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new ModelResponse("Mock-Antwort. In Meilenstein 1 ist noch kein Modell verbunden.", "mock"));
    }
}

/// <summary>Offline speech-to-text provider for Milestone 1, tests and dry runs.</summary>
public sealed class MockSpeechToTextService : ISpeechToTextService
{
    public string ProviderName => "Mock";

    public Task<TranscriptionResult> TranscribeAsync(
        ReadOnlyMemory<byte> pcm16Audio,
        int sampleRate,
        string language = "de",
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var seconds = sampleRate > 0 ? pcm16Audio.Length / (double)(sampleRate * 2) : 0;
        var text = seconds > 0.1 ? "Mock-Transkript" : string.Empty;
        return Task.FromResult(new TranscriptionResult(text, language, 1.0));
    }
}
