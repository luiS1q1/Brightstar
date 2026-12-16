using Brightstar.Core.Models;

namespace Brightstar.Core.Audio;

/// <summary>
/// Routes the pill visualizer to the real microphone during live operation and keeps the
/// synthetic mock level only for UI preview, dry-run and tests.
/// </summary>
public sealed class SwitchableAudioLevelSource : IAudioLevelSource
{
    private readonly IAudioLevelSource _mock;
    private readonly IAudioLevelSource _real;

    public SwitchableAudioLevelSource(IAudioLevelSource mock, IAudioLevelSource real)
    {
        _mock = mock ?? throw new ArgumentNullException(nameof(mock));
        _real = real ?? throw new ArgumentNullException(nameof(real));
    }

    public bool UseRealAudio { get; set; } = true;

    public string SourceName => UseRealAudio ? _real.SourceName : _mock.SourceName;

    public bool IsMock => !UseRealAudio;

    public float GetLevel(double timeSeconds) =>
        UseRealAudio ? _real.GetLevel(timeSeconds) : _mock.GetLevel(timeSeconds);
}
