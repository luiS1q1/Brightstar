using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Brightstar.Core.Configuration;

/// <summary>Loads and saves Brightstar configuration and resolves the Gemini API key.</summary>
public sealed class ConfigStore
{
    public const string GeminiApiKeyEnvironmentVariable = "GEMINI_API_KEY";
    public const string AppDirectoryName = "Brightstar";
    public const string ConfigFileName = "config.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string ConfigPath { get; }

    public string? LastError { get; private set; }

    public ConfigStore(string? configPath = null)
    {
        ConfigPath = string.IsNullOrWhiteSpace(configPath)
            ? Path.Combine(GetDefaultDirectory(), ConfigFileName)
            : configPath;
    }

    public static string GetDefaultDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            AppDirectoryName);

    public BrightstarConfig Load()
    {
        LastError = null;
        BrightstarConfig? config = null;
        var existed = File.Exists(ConfigPath);

        if (existed)
        {
            try
            {
                var json = File.ReadAllText(ConfigPath);
                config = JsonSerializer.Deserialize<BrightstarConfig>(json, JsonOptions);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                LastError = $"Konfiguration konnte nicht gelesen werden: {ex.Message}";
            }
        }

        config ??= new BrightstarConfig();
        config.Normalize();

        if (!existed)
        {
            TrySave(config);
        }

        return config;
    }

    public void Save(BrightstarConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Normalize();

        var directory = Path.GetDirectoryName(ConfigPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(config, JsonOptions);
        var tempPath = ConfigPath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, ConfigPath, overwrite: true);
        LastError = null;
    }

    private void TrySave(BrightstarConfig config)
    {
        try
        {
            Save(config);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastError = $"Konfiguration konnte nicht geschrieben werden: {ex.Message}";
        }
    }

    /// <summary>GEMINI_API_KEY wins over the optional value from config.json.</summary>
    public string? ResolveGeminiApiKey(BrightstarConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var fromEnvironment = Environment.GetEnvironmentVariable(GeminiApiKeyEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return fromEnvironment.Trim();
        }

        return string.IsNullOrWhiteSpace(config.GeminiApiKey) ? null : config.GeminiApiKey.Trim();
    }

    public static bool IsGeminiApiKeySetInEnvironment() =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(GeminiApiKeyEnvironmentVariable));
}
