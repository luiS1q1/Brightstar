namespace Brightstar.Core.Speech;

/// <summary>Local streaming speech recognizer that receives PCM float samples (16 kHz mono).</summary>
public interface IStreamingSpeechRecognizer : IDisposable
{
    /// <summary>False when the local STT model files are missing or could not be loaded.</summary>
    bool IsAvailable { get; }

    event Action<string>? PartialTranscriptReceived;

    event Action<string>? FinalTranscriptReceived;

    /// <summary>Feeds mono float samples in the range -1..1 at 16 kHz.</summary>
    void AcceptWaveform(ReadOnlySpan<float> samples);

    /// <summary>Resets the decoder state for a new utterance.</summary>
    void Reset();

    /// <summary>Flushes the current partial transcript as final when the user stops talking.</summary>
    void CompleteUtterance();
}
