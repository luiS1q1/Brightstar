using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using Brightstar.Core.Diagnostics;

namespace Brightstar.Core.Click;

/// <summary>One JSON line in clicks.jsonl.</summary>
public sealed record ClickDebugEntry(
    DateTimeOffset Timestamp,
    int Stage,
    double LatencyMs,
    int? X,
    int? Y,
    int? NormalizedX,
    int? NormalizedY,
    double? VerifyScore,
    int Retries,
    bool Success,
    string Target,
    bool DryRun);

/// <summary>
/// Optional click debug log. Appends one JSON object per click to
/// <c>%LOCALAPPDATA%\Brightstar\logs\clicks.jsonl</c> when <c>DebugClickLog</c> is enabled.
/// </summary>
public sealed class ClickDebugLog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly object _gate = new();

    public static string DefaultPath => Path.Combine(AppLog.LogDirectory, "clicks.jsonl");

    public ClickDebugLog(string? filePath = null)
    {
        FilePath = string.IsNullOrWhiteSpace(filePath) ? DefaultPath : filePath;
    }

    public string FilePath { get; }

    public void Write(ClickDebugEntry entry)
    {
        try
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var line = JsonSerializer.Serialize(entry, JsonOptions);
            lock (_gate)
            {
                File.AppendAllText(FilePath, line + Environment.NewLine);
            }
        }
        catch
        {
            // Diagnostics must never interfere with the agent.
        }
    }
}
