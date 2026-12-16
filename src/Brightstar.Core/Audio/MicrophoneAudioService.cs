using System.Diagnostics;
using Brightstar.Core.Diagnostics;
using Brightstar.Core.Models;
using NAudio.Wave;

namespace Brightstar.Core.Audio;

/// <summary>
/// Real microphone capture with NAudio (16 kHz, 16-bit, mono, ~40 ms buffers). It provides the
/// smoothed normalized RMS level for the top-pill LED wave and publishes PCM float samples for
/// the local streaming STT service.
/// </summary>
public sealed class MicrophoneAudioService : IAudioLevelSource, IMicrophoneCapture, IDisposable
{
    public const int SampleRate = 16000;
    public const int BitsPerSample = 16;
    public const int Channels = 1;
    public const int BufferMilliseconds = 40;
    public const int BufferCount = 3;

    // Maps a typical speech RMS (~0.05–0.15 full scale) to nearly the full 0..1 LED range.
    private const float RmsGain = 7.5f;
    private const float AttackFactor = 0.55f;
    private const float ReleaseFactor = 0.16f;
    private const double IdleDecaySeconds = 0.18d;

    private readonly object _sync = new();
    private readonly WaveInEvent _waveIn;
    private float _level;
    private long _lastSampleTimestamp;
    private bool _disposed;

    public event Action<float[]>? SamplesAvailable;

    public string SourceName => "Mikrofon";

    public bool IsMock => false;

    public bool IsCapturing { get; private set; }

    public MicrophoneAudioService()
    {
        _waveIn = new WaveInEvent
        {
            DeviceNumber = 0,
            WaveFormat = new WaveFormat(SampleRate, BitsPerSample, Channels),
            BufferMilliseconds = BufferMilliseconds,
            NumberOfBuffers = BufferCount
        };
        _waveIn.DataAvailable += OnDataAvailable;
        _waveIn.RecordingStopped += OnRecordingStopped;
    }

    public void Start()
    {
        if (_disposed) return;

        lock (_sync)
        {
            if (_disposed || IsCapturing) return;

            try
            {
                _waveIn.StartRecording();
                IsCapturing = true;
                Volatile.Write(ref _lastSampleTimestamp, Stopwatch.GetTimestamp());
            }
            catch (Exception ex)
            {
                IsCapturing = false;
                AppLog.Warn($"Mikrofon konnte nicht gestartet werden: {ex.Message}");
            }
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            if (!IsCapturing) return;

            try
            {
                _waveIn.StopRecording();
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Mikrofon konnte nicht sauber gestoppt werden: {ex.Message}");
            }

            IsCapturing = false;
            Volatile.Write(ref _level, 0f);
        }
    }

    public float GetLevel(double timeSeconds)
    {
        var level = Volatile.Read(ref _level);
        if (level <= 0f)
        {
            return 0f;
        }

        var last = Volatile.Read(ref _lastSampleTimestamp);
        if (last > 0)
        {
            var elapsed = (Stopwatch.GetTimestamp() - last) / (double)Stopwatch.Frequency;
            if (elapsed > 0.08d)
            {
                // Decay quickly after the last buffer so silence settles the wave to its center line.
                level *= (float)Math.Exp(-(elapsed - 0.08d) / IdleDecaySeconds);
            }
        }

        return Math.Clamp(level, 0f, 1f);
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (_disposed || e.BytesRecorded < 2)
        {
            return;
        }

        var sampleCount = e.BytesRecorded / 2;
        var samples = new float[sampleCount];
        double sumOfSquares = 0d;

        for (var i = 0; i < sampleCount; i++)
        {
            var offset = i * 2;
            var raw = (short)(e.Buffer[offset] | (e.Buffer[offset + 1] << 8));
            var sample = raw / 32768f;
            samples[i] = sample;
            sumOfSquares += sample * sample;
        }

        var rms = (float)Math.Sqrt(sumOfSquares / sampleCount);
        var normalized = Math.Clamp(rms * RmsGain, 0f, 1f);
        var current = Volatile.Read(ref _level);
        var factor = normalized > current ? AttackFactor : ReleaseFactor;
        Volatile.Write(ref _level, current + (normalized - current) * factor);
        Volatile.Write(ref _lastSampleTimestamp, Stopwatch.GetTimestamp());

        try
        {
            SamplesAvailable?.Invoke(samples);
        }
        catch (Exception ex)
        {
            AppLog.Error("Verarbeitung der Mikrofon-Samples fehlgeschlagen", ex);
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
        {
            AppLog.Warn($"Mikrofon-Aufnahme wurde beendet: {e.Exception.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;

        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                if (IsCapturing)
                {
                    _waveIn.StopRecording();
                }
            }
            catch
            {
                // Best effort during shutdown.
            }

            IsCapturing = false;
            Volatile.Write(ref _level, 0f);
        }

        _waveIn.DataAvailable -= OnDataAvailable;
        _waveIn.RecordingStopped -= OnRecordingStopped;
        SamplesAvailable = null;

        try
        {
            _waveIn.Dispose();
        }
        catch
        {
            // Best effort during shutdown.
        }
    }
}
