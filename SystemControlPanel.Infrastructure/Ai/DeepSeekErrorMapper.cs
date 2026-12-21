using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using SystemControlPanel.Domain.Errors;

namespace SystemControlPanel.Infrastructure.Ai;

/// <summary>Преобразует HTTP-ответы DeepSeek в типизированные ошибки <see cref="AiApiException"/>.</summary>
internal static class DeepSeekErrorMapper
{
    public static AiApiException FromResponse(int statusCode, string? responseBody, HttpResponseMessage? response)
    {
        string? providerMessage = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(responseBody))
            {
                using var doc = JsonDocument.Parse(responseBody);
                if (doc.RootElement.TryGetProperty("error", out var errorElement) &&
                    errorElement.ValueKind == JsonValueKind.Object &&
                    errorElement.TryGetProperty("message", out var messageElement) &&
                    messageElement.ValueKind == JsonValueKind.String)
                {
                    providerMessage = messageElement.GetString();
                }
            }
        }
        catch (JsonException)
        {
            // Тело ошибки не является JSON — используем только статус.
        }

        var kind = statusCode switch
        {
            400 or 422 => AiErrorKind.InvalidRequest,
            401 => AiErrorKind.Unauthorized,
            402 => AiErrorKind.InsufficientBalance,
            413 => AiErrorKind.PayloadTooLarge,
            429 => AiErrorKind.RateLimited,
            >= 500 => AiErrorKind.ServerError,
            _ => AiErrorKind.Unknown,
        };

        var message = string.IsNullOrWhiteSpace(providerMessage)
            ? $"Сервис вернул HTTP {statusCode}."
            : providerMessage.Trim();

        return new AiApiException(kind, message, statusCode, GetRequestId(response), GetRetryAfter(response));
    }

    public static string? GetRequestId(HttpResponseMessage? response)
    {
        if (response is null)
        {
            return null;
        }

        foreach (var header in new[] { "x-request-id", "x-ds-request-id", "x-trace-id" })
        {
            if (response.Headers.TryGetValues(header, out var values) || response.Content.Headers.TryGetValues(header, out values))
            {
                var value = values.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }

        return null;
    }

    public static TimeSpan? GetRetryAfter(HttpResponseMessage? response)
    {
        if (response is null)
        {
            return null;
        }

        RetryConditionHeaderValue? retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
        {
            return delta;
        }

        if (retryAfter?.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                return wait;
            }
        }

        return null;
    }

    public static TimeSpan ParseDurationSecondsHeader(HttpResponseMessage response, string headerName)
    {
        if (response.Headers.TryGetValues(headerName, out var values))
        {
            var raw = values.FirstOrDefault();
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0)
            {
                return TimeSpan.FromSeconds(seconds);
            }
        }

        return TimeSpan.Zero;
    }
}
