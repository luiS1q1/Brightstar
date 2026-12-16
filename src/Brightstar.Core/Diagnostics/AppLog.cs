using System.Globalization;
using System.IO;

namespace Brightstar.Core.Diagnostics;

/// <summary>Tiny thread-safe file logger. Logging must never break the app.</summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private static string? _logFilePath;

    public static string LogDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Brightstar", "logs");

    public static string DefaultLogFilePath => Path.Combine(LogDirectory, "brightstar.log");

    public static string? LogFilePath => _logFilePath ?? DefaultLogFilePath;

    public static void Initialize(string? logFilePath = null)
    {
        _logFilePath = string.IsNullOrWhiteSpace(logFilePath) ? DefaultLogFilePath : logFilePath;
        var directory = Path.GetDirectoryName(_logFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            try
            {
                Directory.CreateDirectory(directory);
            }
            catch
            {
                // Ignore; writes will fail silently.
            }
        }
    }

    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message, Exception? exception = null)
    {
        var suffix = exception is null ? string.Empty : $" | {exception.GetType().Name}: {exception.Message}";
        Write("ERROR", message + suffix);
    }

    private static void Write(string level, string message)
    {
        try
        {
            var path = LogFilePath!;
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var line = string.Create(
                CultureInfo.InvariantCulture,
                $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} [{level}] {message}{Environment.NewLine}");

            lock (Gate)
            {
                File.AppendAllText(path, line);
            }
        }
        catch
        {
            // Diagnostics must never interfere with the agent.
        }
    }
}
