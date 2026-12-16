namespace Brightstar.Core.Speech;

/// <summary>Gate decision of the trained eager command splitter.</summary>
public enum EagerGate
{
    Wait,
    EmitPrefix,
    CommitFinal,
    AbortReplace
}

/// <summary>Result of one splitter pass over a partial or final transcript.</summary>
public sealed record EagerSplitDecision(
    EagerGate Gate,
    float Confidence,
    string Cmd1Text,
    string RemainderText);

/// <summary>Local command splitter that decides whether a partial transcript can already run.</summary>
public interface IEagerCommandSplitter : IDisposable
{
    bool IsAvailable { get; }

    EagerSplitDecision Decide(string text);
}

/// <summary>Subword tag indices needed to extract CMD1 and the remainder from token logits.</summary>
public sealed record EagerLabelSet(int Cmd1Begin, int Cmd1Inside, int Split, int TagCount = 7)
{
    public static EagerLabelSet Default { get; } = new(1, 2, 3, 7);
}

/// <summary>
/// Pure post-processing of the dual-head ONNX outputs: gate softmax plus strict CMD1 extraction
/// up to the first B-SPLIT token. Kept separate from ONNX so it is testable without the model.
/// </summary>
public static class EagerSplitDecisionDecoder
{
    public const int GateCount = 4;
    public const int TagCount = 7;

    public static EagerSplitDecision Decode(
        ReadOnlySpan<float> gateLogits,
        ReadOnlySpan<float> tokenLogits,
        int sequenceLength,
        ReadOnlySpan<int> tokenWordIndex,
        IReadOnlyList<string> words,
        EagerLabelSet? labels = null)
    {
        ArgumentNullException.ThrowIfNull(words);
        labels ??= EagerLabelSet.Default;

        var gate = MapGate(gateLogits, out var confidence);
        if (gate == EagerGate.Wait)
        {
            return new EagerSplitDecision(EagerGate.Wait, confidence, string.Empty, string.Empty);
        }

        var maxPosition = Math.Min(sequenceLength, tokenWordIndex.Length);
        var collectedWords = new List<int>();
        var lastCollectedWord = -1;
        var splitWord = -1;
        var tagCount = Math.Max(1, labels.TagCount);

        for (var position = 0; position < maxPosition; position++)
        {
            var wordIndex = tokenWordIndex[position];
            if (wordIndex < 0)
            {
                continue; // [CLS], [SEP], padding
            }

            var logitsOffset = position * tagCount;
            if (logitsOffset + tagCount > tokenLogits.Length)
            {
                break;
            }

            var tag = ArgMax(tokenLogits.Slice(logitsOffset, tagCount));

            if (tag == labels.Split)
            {
                // Strictly stop at the first B-SPLIT token: nothing from clause 2 may enter CMD1.
                splitWord = wordIndex;
                break;
            }

            if (tag == labels.Cmd1Begin || tag == labels.Cmd1Inside)
            {
                if (wordIndex >= 0 && wordIndex < words.Count && wordIndex != lastCollectedWord)
                {
                    collectedWords.Add(wordIndex);
                    lastCollectedWord = wordIndex;
                }
            }
        }

        var cmd1 = string.Empty;
        if (collectedWords.Count > 0)
        {
            cmd1 = string.Join(' ', collectedWords.Select(index => words[index])).Trim();
        }

        var remainder = string.Empty;
        if (splitWord >= 0 && splitWord < words.Count)
        {
            // Includes the split connector(s), e.g. "und dann", so the coordinator can strip them.
            remainder = string.Join(' ', words.Skip(splitWord)).Trim();
        }

        return new EagerSplitDecision(gate, confidence, cmd1, remainder);
    }

    private static EagerGate MapGate(ReadOnlySpan<float> gateLogits, out float confidence)
    {
        var count = Math.Min(gateLogits.Length, GateCount);
        if (count <= 0)
        {
            confidence = 0f;
            return EagerGate.Wait;
        }

        var bestIndex = 0;
        var bestLogit = gateLogits[0];
        for (var i = 1; i < count; i++)
        {
            if (gateLogits[i] > bestLogit)
            {
                bestLogit = gateLogits[i];
                bestIndex = i;
            }
        }

        double sum = 0d;
        for (var i = 0; i < count; i++)
        {
            sum += Math.Exp(gateLogits[i] - bestLogit);
        }

        confidence = sum > 0d ? (float)(1d / sum) : 0f;

        return bestIndex switch
        {
            1 => EagerGate.EmitPrefix,
            2 => EagerGate.CommitFinal,
            3 => EagerGate.AbortReplace,
            _ => EagerGate.Wait
        };
    }

    private static int ArgMax(ReadOnlySpan<float> values)
    {
        var bestIndex = 0;
        var best = values[0];
        for (var i = 1; i < values.Length; i++)
        {
            if (values[i] > best)
            {
                best = values[i];
                bestIndex = i;
            }
        }

        return bestIndex;
    }
}
