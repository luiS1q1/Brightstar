namespace Brightstar.Core.Audio;

/// <summary>PCM microphone capture abstraction (16 kHz, 16-bit, mono).</summary>
public interface IMicrophoneCapture : IDisposable
{
    bool IsCapturing { get; }

    /// <summary>Raised for every captured buffer with normalized float samples in the range -1..1.</summary>
    event Action<float[]>? SamplesAvailable;

    void Start();

    void Stop();
}
