using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Brightstar.Core.Providers.Gemini;

/// <summary>Non-success HTTP status from the Gemini API.</summary>
public class GeminiApiException : Exception
{
    public GeminiApiException(int statusCode, string message) : base(message)
    {
        StatusCode = statusCode;
    }

    public int StatusCode { get; }
}

/// <summary>HTTP 429 after all short exponential-backoff retries were used.</summary>
public sealed class GeminiRateLimitException : Exception
{
    public GeminiRateLimitException() : base("API-Limit erreicht.")
    {
    }
}

/// <summary>The Gemini response could not be interpreted.</summary>
public sealed class GeminiResponseException : Exception
{
    public GeminiResponseException(string message) : base(message)
    {
    }
}

/// <summary>
/// Minimal Gemini REST client built only on <see cref="HttpClient"/>. Sends the API key in the
/// <c>x-goog-api-key</c> header and retries HTTP 429 with short exponential backoff (respecting
/// Retry-After when present). Cancellation tokens abort in-flight requests immediately.
/// </summary>
public sealed class GeminiApiClient : IDisposable
{
    public const string DefaultBaseUrl = "https://generativelanguage.googleapis.com/v1beta";
    public const int DefaultMaxRetries = 2;

    public static readonly TimeSpan DefaultBaseRetryDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(5);

    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly string _apiKey;
    private readonly string _baseUrl;
    private readonly int _maxRetries;
    private readonly TimeSpan _baseRetryDelay;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public GeminiApiClient(
        string apiKey,
        HttpClient? httpClient = null,
        string? baseUrl = null,
        int maxRetries = DefaultMaxRetries,
        TimeSpan? baseRetryDelay = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ArgumentException("Gemini API key must not be empty.", nameof(apiKey));
        }

        _apiKey = apiKey.Trim();
        _ownsHttpClient = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        _baseUrl = string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl.TrimEnd('/');
        _maxRetries = Math.Max(0, maxRetries);
        _baseRetryDelay = baseRetryDelay ?? DefaultBaseRetryDelay;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>POSTs a JSON payload to a path relative to the API base URL and returns the body.</summary>
    public async Task<string> SendJsonAsync(string relativePath, object payload, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentNullException.ThrowIfNull(payload);

        var body = JsonSerializer.Serialize(payload);
        var url = $"{_baseUrl}/{relativePath.TrimStart('/')}";

        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.TryAddWithoutValidation("x-goog-api-key", _apiKey);
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");

            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                if (attempt < _maxRetries)
                {
                    var delay = ComputeRetryDelay(response, attempt);
                    await _delay(delay, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                throw new GeminiRateLimitException();
            }

            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new GeminiApiException((int)response.StatusCode, ExtractErrorMessage(errorBody));
        }
    }

    /// <summary>Calls <c>models/{model}:generateContent</c> and returns the concatenated text.</summary>
    public async Task<string> GenerateContentAsync(string model, object requestBody, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new ArgumentException("Model ID must not be empty.", nameof(model));
        }

        var path = $"models/{Uri.EscapeDataString(model.Trim())}:generateContent";
        var json = await SendJsonAsync(path, requestBody, cancellationToken).ConfigureAwait(false);
        return ExtractText(json);
    }

    /// <summary>Extracts the text parts from a generateContent response, skipping thought parts.</summary>
    public static string ExtractText(string responseJson)
    {
        try
        {
            using var document = JsonDocument.Parse(responseJson);
            var root = document.RootElement;

            if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                var message = error.TryGetProperty("message", out var errorMessage) ? errorMessage.GetString() : null;
                throw new GeminiApiException(0, message ?? "Gemini error.");
            }

            if (!root.TryGetProperty("candidates", out var candidates) ||
                candidates.ValueKind != JsonValueKind.Array ||
                candidates.GetArrayLength() == 0)
            {
                throw new GeminiResponseException("Gemini-Antwort enthält keine Kandidaten.");
            }

            var candidate = candidates[0];
            if (!candidate.TryGetProperty("content", out var content) ||
                !content.TryGetProperty("parts", out var parts) ||
                parts.ValueKind != JsonValueKind.Array)
            {
                throw new GeminiResponseException("Gemini-Antwort enthält keinen Inhalt.");
            }

            var builder = new StringBuilder();
            foreach (var part in parts.EnumerateArray())
            {
                if (part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                if (part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                {
                    builder.Append(text.GetString());
                }
            }

            var result = builder.ToString();
            if (result.Length == 0)
            {
                throw new GeminiResponseException("Gemini-Antwort enthält keinen Text.");
            }

            return result;
        }
        catch (JsonException ex)
        {
            throw new GeminiResponseException($"Gemini-Antwort ist kein gültiges JSON: {ex.Message}");
        }
    }

    private TimeSpan ComputeRetryDelay(HttpResponseMessage response, int attempt)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter is not null)
        {
            if (retryAfter.Delta is TimeSpan delta && delta > TimeSpan.Zero)
            {
                return delta > MaxRetryDelay ? MaxRetryDelay : delta;
            }

            if (retryAfter.Date is DateTimeOffset date)
            {
                var wait = date - DateTimeOffset.UtcNow;
                if (wait > TimeSpan.Zero)
                {
                    return wait > MaxRetryDelay ? MaxRetryDelay : wait;
                }
            }
        }

        var backoffMs = _baseRetryDelay.TotalMilliseconds * Math.Pow(2, attempt);
        return TimeSpan.FromMilliseconds(Math.Min(backoffMs, MaxRetryDelay.TotalMilliseconds));
    }

    private static string ExtractErrorMessage(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.Object &&
                error.TryGetProperty("message", out var message) &&
                message.ValueKind == JsonValueKind.String)
            {
                return message.GetString() ?? "Gemini API error.";
            }
        }
        catch (JsonException)
        {
            // Fall through to the raw body.
        }

        return string.IsNullOrWhiteSpace(body) ? "Gemini API error." : body.Trim();
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }
}
