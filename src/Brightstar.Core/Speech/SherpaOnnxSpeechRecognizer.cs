using System.IO;
using Brightstar.Core.Diagnostics;
using SherpaOnnx;

namespace Brightstar.Core.Speech;

/// <summary>
/// Local German streaming speech recognition with sherpa-onnx (streaming Zipformer transducer).
/// When the model files are missing, <see cref="IsAvailable"/> is false and the service degrades
/// gracefully with a clear log entry instead of crashing.
/// </summary>
public sealed class SherpaOnnxSpeechRecognizer : IStreamingSpeechRecognizer
{
    public const int SampleRate = 16000;
    private const int FeatureDim = 80;

    private readonly object _sync = new();
    private readonly OnlineRecognizer? _recognizer;
    private readonly OnlineStream? _stream;
    private readonly string? _unavailableReason;
    private string _lastPartial = string.Empty;
    private bool _disposed;

    public event Action<string>? PartialTranscriptReceived;

    public event Action<string>? FinalTranscriptReceived;

    public bool IsAvailable => _recognizer is not null && _stream is not null;

    public string? UnavailableReason => _unavailableReason;

    public string ModelDirectory { get; }

    public SherpaOnnxSpeechRecognizer(string? modelDirectory = null)
    {
        ModelDirectory = string.IsNullOrWhiteSpace(modelDirectory)
            ? Configuration.BrightstarConfig.GetDefaultSttModelDir()
            : modelDirectory.Trim();

        if (!TryFindModelFiles(ModelDirectory, out var encoder, out var decoder, out var joiner, out var tokens, out var missing))
        {
            _unavailableReason =
                $"Lokales STT nicht verfügbar: Modell in '{ModelDirectory}' unvollständig " +
                $"(fehlend: {missing}). Erwartet werden encoder*.onnx, decoder*.onnx, joiner*.onnx und tokens.txt.";
            AppLog.Warn(_unavailableReason);
            return;
        }

        try
        {
            var config = new OnlineRecognizerConfig
            {
                FeatConfig = new FeatureConfig
                {
                    SampleRate = SampleRate,
                    FeatureDim = FeatureDim
                },
                ModelConfig = new OnlineModelConfig
                {
                    Transducer = new OnlineTransducerModelConfig
                    {
                        Encoder = encoder,
                        Decoder = decoder,
                        Joiner = joiner
                    },
                    Tokens = tokens,
                    NumThreads = 2,
                    Provider = "cpu",
                    // The Kroko 2025-08-06 export has model_type=zipformer2 in its metadata.
                    ModelType = "zipformer2",
                    Debug = 0
                },
                DecodingMethod = "greedy_search",
                MaxActivePaths = 4,
                EnableEndpoint = 1,
                Rule1MinTrailingSilence = 2.4f,
                Rule2MinTrailingSilence = 1.2f,
                Rule3MinUtteranceLength = 20f
            };

            var recognizer = new OnlineRecognizer(config);
            var stream = recognizer.CreateStream();
            _recognizer = recognizer;
            _stream = stream;

            AppLog.Info(
                $"Lokales STT geladen: {Path.GetFileName(encoder)}, {Path.GetFileName(decoder)}, " +
                $"{Path.GetFileName(joiner)} ({Path.GetFileName(tokens)}).");
        }
        catch (Exception ex)
        {
            _unavailableReason = $"Lokales STT konnte nicht geladen werden: {ex.Message}";
            AppLog.Warn(_unavailableReason);
            _recognizer = null;
            _stream = null;
        }
    }

    /// <summary>Finds encoder/decoder/joiner ONNX files and tokens.txt; prefers INT8 encoder/joiner.</summary>
    public static bool TryFindModelFiles(
        string directory,
        out string encoder,
        out string decoder,
        out string joiner,
        out string tokens,
        out string missing)
    {
        encoder = decoder = joiner = tokens = string.Empty;
        missing = string.Empty;

        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            missing = "Modellordner";
            return false;
        }

        var onnxFiles = Directory
            .EnumerateFiles(directory, "*.onnx", SearchOption.TopDirectoryOnly)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var tokensPath = Path.Combine(directory, "tokens.txt");
        if (!File.Exists(tokensPath))
        {
            tokensPath = onnxFiles.FirstOrDefault(path =>
                string.Equals(Path.GetFileName(path), "tokens.txt", StringComparison.OrdinalIgnoreCase)) ?? tokensPath;
        }

        encoder = FindPreferred(onnxFiles, "encoder", preferInt8: true);
        decoder = FindPreferred(onnxFiles, "decoder", preferInt8: false);
        joiner = FindPreferred(onnxFiles, "joiner", preferInt8: true);
        tokens = File.Exists(tokensPath) ? tokensPath : string.Empty;

        var missingParts = new List<string>();
        if (encoder.Length == 0) missingParts.Add("encoder*.onnx");
        if (decoder.Length == 0) missingParts.Add("decoder*.onnx");
        if (joiner.Length == 0) missingParts.Add("joiner*.onnx");
        if (tokens.Length == 0) missingParts.Add("tokens.txt");

        missing = string.Join(", ", missingParts);
        return missingParts.Count == 0;
    }

    private static string FindPreferred(string[] files, string role, bool preferInt8)
    {
        var matches = files
            .Where(path => Path.GetFileName(path).Contains(role, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matches.Length == 0)
        {
            return string.Empty;
        }

        var preferred = matches.FirstOrDefault(path =>
            Path.GetFileName(path).Contains("int8", StringComparison.OrdinalIgnoreCase));
        if (preferInt8 && preferred is not null)
        {
            return preferred;
        }

        if (!preferInt8)
        {
            var full = matches.FirstOrDefault(path =>
                !Path.GetFileName(path).Contains("int8", StringComparison.OrdinalIgnoreCase));
            return full ?? matches[0];
        }

        return matches[0];
    }

    public void AcceptWaveform(ReadOnlySpan<float> samples)
    {
        if (!IsAvailable || samples.IsEmpty || _disposed)
        {
            return;
        }

        var buffer = samples.ToArray();
        string? partial = null;
        string? final = null;

        lock (_sync)
        {
            if (_disposed || _recognizer is null || _stream is null)
            {
                return;
            }

            try
            {
                _stream.AcceptWaveform(SampleRate, buffer);

                while (_recognizer.IsReady(_stream))
                {
                    _recognizer.Decode(_stream);
                    var text = _recognizer.GetResult(_stream).Text?.Trim() ?? string.Empty;
                    if (text.Length > 0 && !string.Equals(text, _lastPartial, StringComparison.Ordinal))
                    {
                        _lastPartial = text;
                        partial = text;
                    }
                }

                if (_recognizer.IsEndpoint(_stream))
                {
                    var text = _recognizer.GetResult(_stream).Text?.Trim() ?? string.Empty;
                    if (text.Length > 0)
                    {
                        final = text;
                    }

                    _recognizer.Reset(_stream);
                    _lastPartial = string.Empty;
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("STT-Dekodierung fehlgeschlagen", ex);
            }
        }

        if (partial is not null)
        {
            PartialTranscriptReceived?.Invoke(partial);
        }

        if (final is not null)
        {
            FinalTranscriptReceived?.Invoke(final);
        }
    }

    public void Reset()
    {
        if (!IsAvailable || _disposed)
        {
            return;
        }

        lock (_sync)
        {
            if (_disposed || _recognizer is null || _stream is null)
            {
                return;
            }

            try
            {
                _recognizer.Reset(_stream);
            }
            catch (Exception ex)
            {
                AppLog.Error("STT-Reset fehlgeschlagen", ex);
            }

            _lastPartial = string.Empty;
        }
    }

    public void CompleteUtterance()
    {
        if (!IsAvailable || _disposed)
        {
            return;
        }

        string? final = null;

        lock (_sync)
        {
            if (_disposed || _recognizer is null || _stream is null)
            {
                return;
            }

            try
            {
                while (_recognizer.IsReady(_stream))
                {
                    _recognizer.Decode(_stream);
                }

                var text = _recognizer.GetResult(_stream).Text?.Trim() ?? string.Empty;
                if (text.Length > 0)
                {
                    final = text;
                }

                _recognizer.Reset(_stream);
                _lastPartial = string.Empty;
            }
            catch (Exception ex)
            {
                AppLog.Error("STT-Abschluss fehlgeschlagen", ex);
            }
        }

        if (final is not null)
        {
            FinalTranscriptReceived?.Invoke(final);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        PartialTranscriptReceived = null;
        FinalTranscriptReceived = null;

        lock (_sync)
        {
            try
            {
                _stream?.Dispose();
            }
            catch
            {
                // Best effort during shutdown.
            }

            try
            {
                _recognizer?.Dispose();
            }
            catch
            {
                // Best effort during shutdown.
            }
        }
    }
}
