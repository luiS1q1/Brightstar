using System.IO;
using System.Text.Json;
using Brightstar.Core.Configuration;
using Brightstar.Core.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace Brightstar.Core.Speech;

/// <summary>
/// CPU-only ONNX INT8 eager command splitter (Dual-Head DistilBERT). It runs with
/// IntraOpNumThreads = 4 and never touches GPU/VRAM. Missing files degrade gracefully.
/// </summary>
public sealed class OnnxEagerCommandSplitter : IEagerCommandSplitter, IDisposable
{
    public const int MaxLength = 64;
    public const int IntraOpThreads = 4;
    public const string ModelFileName = "model_int8.onnx";
    public const string LabelsFileName = "labels.json";
    public const string VocabFileName = "vocab.txt";
    public const string TokenizerFallbackFileName = "tokenizer.model";

    private readonly object _sync = new();
    private readonly InferenceSession? _session;
    private readonly BertTokenizer? _tokenizer;
    private readonly EagerLabelSet _labels = EagerLabelSet.Default;
    private readonly string? _unavailableReason;
    private bool _disposed;

    public bool IsAvailable => _session is not null && _tokenizer is not null;

    public string? UnavailableReason => _unavailableReason;

    public string ModelDirectory { get; } = string.Empty;

    public OnnxEagerCommandSplitter(string? configuredModelDirectory = null)
    {
        var resolved = ResolveModelDirectory(configuredModelDirectory, out var modelPath, out var labelsPath, out var vocabPath, out var missing);
        ModelDirectory = resolved;

        if (missing.Length > 0 || modelPath is null || labelsPath is null || vocabPath is null)
        {
            _unavailableReason =
                $"Eager-Splitter nicht verfügbar: Modell in '{ModelDirectory}' unvollständig ({missing}). " +
                $"Erwartet werden {ModelFileName}, {LabelsFileName} und {VocabFileName} oder {TokenizerFallbackFileName}.";
            AppLog.Warn(_unavailableReason);
            return;
        }

        try
        {
            _labels = ReadLabels(labelsPath);
            _tokenizer = BertTokenizer.Create(vocabPath, new BertOptions
            {
                // The input is normalized with ToLowerInvariant() before tokenization.
                LowerCaseBeforeTokenization = false,
                ApplyBasicTokenization = true
            });

            var options = new SessionOptions
            {
                IntraOpNumThreads = IntraOpThreads,
                InterOpNumThreads = 1,
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
            };
            options.AppendExecutionProvider_CPU();

            _session = new InferenceSession(modelPath, options);
            AppLog.Info(
                $"Eager-Splitter geladen: {modelPath} (CPU, {IntraOpThreads} Threads, " +
                $"Vocab={Path.GetFileName(vocabPath)}).");
        }
        catch (Exception ex)
        {
            _unavailableReason = $"Eager-Splitter konnte nicht geladen werden: {ex.Message}";
            AppLog.Warn(_unavailableReason);
            _session?.Dispose();
            _session = null;
            _tokenizer = null;
        }
    }

    /// <summary>Resolves the model directory: configured/default first, then models\eager-splitter next to the exe.</summary>
    public static string ResolveModelDirectory(
        string? configuredModelDirectory,
        out string? modelPath,
        out string? labelsPath,
        out string? vocabPath,
        out string missing)
    {
        var configured = string.IsNullOrWhiteSpace(configuredModelDirectory)
            ? BrightstarConfig.GetDefaultEagerSplitterModelDir()
            : configuredModelDirectory.Trim();
        var fallback = Path.Combine(AppContext.BaseDirectory, "models", BrightstarConfig.DefaultEagerSplitterModelFolderName);

        foreach (var candidate in new[] { configured, fallback })
        {
            if (TryResolveFiles(candidate, out var model, out var labels, out var vocab, out var missingHere))
            {
                modelPath = model;
                labelsPath = labels;
                vocabPath = vocab;
                missing = string.Empty;
                return candidate;
            }
        }

        TryResolveFiles(configured, out _, out _, out _, out var missingConfigured);
        modelPath = labelsPath = vocabPath = null;
        var fallbackHint = Directory.Exists(fallback) ? string.Empty : $"; Fallback '{fallback}' fehlt ebenfalls";
        missing = missingConfigured + fallbackHint;
        return configured;
    }

    private static bool TryResolveFiles(
        string directory,
        out string modelPath,
        out string labelsPath,
        out string vocabPath,
        out string missing)
    {
        modelPath = labelsPath = vocabPath = string.Empty;
        var missingParts = new List<string>();

        var model = Path.Combine(directory, ModelFileName);
        if (File.Exists(model))
        {
            modelPath = model;
        }
        else
        {
            missingParts.Add(ModelFileName);
        }

        var labels = Path.Combine(directory, LabelsFileName);
        if (File.Exists(labels))
        {
            labelsPath = labels;
        }
        else
        {
            missingParts.Add(LabelsFileName);
        }

        var vocab = Path.Combine(directory, VocabFileName);
        if (!File.Exists(vocab))
        {
            vocab = Path.Combine(directory, TokenizerFallbackFileName);
        }

        if (File.Exists(vocab))
        {
            vocabPath = vocab;
        }
        else
        {
            missingParts.Add($"{VocabFileName}/{TokenizerFallbackFileName}");
        }

        missing = string.Join(", ", missingParts);
        return missingParts.Count == 0;
    }

    private static EagerLabelSet ReadLabels(string labelsPath)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(labelsPath));
            if (document.RootElement.TryGetProperty("token_tags", out var tags) &&
                tags.ValueKind == JsonValueKind.Array)
            {
                var names = tags.EnumerateArray()
                    .Select(element => element.GetString() ?? string.Empty)
                    .ToList();
                var cmd1Begin = names.FindIndex(name => name == "B-CMD1");
                var cmd1Inside = names.FindIndex(name => name == "I-CMD1");
                var split = names.FindIndex(name => name == "B-SPLIT");
                if (cmd1Begin >= 0 && cmd1Inside >= 0 && split >= 0)
                {
                    return new EagerLabelSet(cmd1Begin, cmd1Inside, split, Math.Max(names.Count, EagerSplitDecisionDecoder.TagCount));
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"labels.json konnte nicht gelesen werden, Standard-Tags werden verwendet: {ex.Message}");
        }

        return EagerLabelSet.Default;
    }

    public EagerSplitDecision Decide(string text)
    {
        if (_disposed || !IsAvailable || string.IsNullOrWhiteSpace(text))
        {
            return new EagerSplitDecision(EagerGate.Wait, 0f, string.Empty, string.Empty);
        }

        try
        {
            return Infer(text);
        }
        catch (Exception ex)
        {
            AppLog.Error("Eager-Splitter-Inferenz fehlgeschlagen", ex);
            return new EagerSplitDecision(EagerGate.Wait, 0f, string.Empty, string.Empty);
        }
    }

    private EagerSplitDecision Infer(string text)
    {
        // Mandatory normalization: lowercase first, then split at whitespace into words.
        var normalized = text.ToLowerInvariant().Trim();
        var words = normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return new EagerSplitDecision(EagerGate.Wait, 0f, string.Empty, string.Empty);
        }

        var inputIds = new long[MaxLength];
        var attentionMask = new long[MaxLength];
        var tokenWordIndex = new int[MaxLength];
        Array.Fill(tokenWordIndex, -1);

        var clsId = _tokenizer!.ClassificationTokenId;
        var sepId = _tokenizer.SeparatorTokenId;
        var padId = _tokenizer.PaddingTokenId;

        var cursor = 0;
        inputIds[cursor] = clsId;
        attentionMask[cursor] = 1;
        cursor++;

        var capacity = MaxLength - 2; // reserve [CLS] and [SEP]
        var contentCount = 0;

        for (var wordIndex = 0; wordIndex < words.Length && contentCount < capacity; wordIndex++)
        {
            IReadOnlyList<int> subwordIds;
            try
            {
                subwordIds = _tokenizer.EncodeToIds(words[wordIndex], addSpecialTokens: false);
            }
            catch
            {
                subwordIds = new[] { _tokenizer.UnknownTokenId };
            }

            foreach (var tokenId in subwordIds)
            {
                if (contentCount >= capacity)
                {
                    break;
                }

                inputIds[cursor] = tokenId;
                attentionMask[cursor] = 1;
                // Remember the word index for each subword; the first subword identifies the word.
                tokenWordIndex[cursor] = wordIndex;
                cursor++;
                contentCount++;
            }
        }

        inputIds[cursor] = sepId;
        attentionMask[cursor] = 1;
        cursor++;

        for (var i = cursor; i < MaxLength; i++)
        {
            inputIds[i] = padId < 0 ? 0 : padId;
            attentionMask[i] = 0;
        }

        var idsTensor = new DenseTensor<long>(new Memory<long>(inputIds), new[] { 1, MaxLength });
        var maskTensor = new DenseTensor<long>(new Memory<long>(attentionMask), new[] { 1, MaxLength });

        var inputs = new[]
        {
            NamedOnnxValue.CreateFromTensor("input_ids", idsTensor),
            NamedOnnxValue.CreateFromTensor("attention_mask", maskTensor)
        };

        lock (_sync)
        {
            if (_disposed)
            {
                return new EagerSplitDecision(EagerGate.Wait, 0f, string.Empty, string.Empty);
            }

            using var results = _session!.Run(inputs, new[] { "gate_logits", "token_logits" });

            float[]? gateLogits = null;
            float[]? tokenLogits = null;
            foreach (var result in results)
            {
                if (result.Name == "gate_logits")
                {
                    gateLogits = result.AsEnumerable<float>().ToArray();
                }
                else if (result.Name == "token_logits")
                {
                    tokenLogits = result.AsEnumerable<float>().ToArray();
                }
            }

            if (gateLogits is null || tokenLogits is null)
            {
                return new EagerSplitDecision(EagerGate.Wait, 0f, string.Empty, string.Empty);
            }

            var tagCount = _labels.TagCount > 0 ? _labels.TagCount : EagerSplitDecisionDecoder.TagCount;
            var sequenceLength = tokenLogits.Length / tagCount;
            return EagerSplitDecisionDecoder.Decode(
                gateLogits,
                tokenLogits,
                sequenceLength,
                tokenWordIndex,
                words,
                _labels);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_sync)
        {
            try
            {
                _session?.Dispose();
            }
            catch
            {
                // Best effort during shutdown.
            }
        }
    }
}
