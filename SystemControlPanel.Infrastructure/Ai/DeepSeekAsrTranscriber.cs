using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Errors;
using SystemControlPanel.Domain.Models;

namespace SystemControlPanel.Infrastructure.Ai;

/// <summary>
/// Клиент DeepSeek Speech-to-Text. Каждый запрос — один WAV-файл (до 120 с и 8 МиБ),
/// ответ содержит полный текст, поэтому сегментация выполняется на стороне приложения.
/// </summary>
public sealed class DeepSeekAsrTranscriber : ITranscriber
{
    private static readonly Serilog.ILogger Log = Serilog.Log.ForContext<DeepSeekAsrTranscriber>();

    private readonly HttpClient _http;
    private readonly DeepSeekEndpoint _endpoint;
    private readonly ISecretStore _secrets;
    private readonly DeepSeekClientOptions _options;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public DeepSeekAsrTranscriber(
        HttpClient http,
        DeepSeekEndpoint endpoint,
        ISecretStore secrets,
        DeepSeekClientOptions? options = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _options = options ?? new DeepSeekClientOptions();
        _delay = delay ?? Task.Delay;
        _http.Timeout = Timeout.InfiniteTimeSpan;
    }

    /// <inheritdoc />
    public async Task<TranscriptResult> TranscribeAsync(AudioSegment segment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(segment);

        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var request = CreateRequest(segment);
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(_options.AsrTimeout);

                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new AiApiException(AiErrorKind.Timeout, "Служба распознавания речи не ответила вовремя.");
                }
                catch (HttpRequestException ex)
                {
                    throw new AiApiException(AiErrorKind.Network, "Не удалось связаться со службой распознавания речи.", innerException: ex);
                }

                if (response.IsSuccessStatusCode)
                {
                    using (response)
                    {
                        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                        return ParseResult(body, response);
                    }
                }

                using (response)
                {
                    string errorBody;
                    try
                    {
                        using var bodyCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        bodyCts.CancelAfter(_options.ErrorBodyTimeout);
                        errorBody = await response.Content.ReadAsStringAsync(bodyCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        errorBody = string.Empty;
                    }

                    throw DeepSeekErrorMapper.FromResponse((int)response.StatusCode, errorBody, response);
                }
            }
            catch (AiApiException ex) when (ex.IsTransient && attempt < _options.MaxAttempts)
            {
                var delay = ComputeDelay(attempt, ex.RetryAfter);
                Log.Warning(
                    "DeepSeek ASR request failed (attempt {Attempt}/{MaxAttempts}): {Kind}, HTTP {Status}, requestId {RequestId}, retry in {DelayMs} ms",
                    attempt, _options.MaxAttempts, ex.Kind, ex.StatusCode, ex.RequestId, (int)delay.TotalMilliseconds);
                await _delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private HttpRequestMessage CreateRequest(AudioSegment segment)
    {
        var key = _secrets.GetApiKey();
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new AiApiException(AiErrorKind.MissingApiKey, "Ключ API не указан.");
        }

        var request = new HttpRequestMessage(HttpMethod.Post, _endpoint.AsrUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(segment.WavBytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, "file", "segment.wav");
        request.Content = form;
        return request;
    }

    private static TranscriptResult ParseResult(string body, HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var text = root.TryGetProperty("text", out var textElement) && textElement.ValueKind == JsonValueKind.String
            ? textElement.GetString() ?? string.Empty
            : string.Empty;
        var duration = root.TryGetProperty("duration_ms", out var durationElement) && durationElement.TryGetInt32(out var value)
            ? value
            : 0;
        var requestId = root.TryGetProperty("request_id", out var requestIdElement) && requestIdElement.ValueKind == JsonValueKind.String
            ? requestIdElement.GetString()
            : DeepSeekErrorMapper.GetRequestId(response);

        return new TranscriptResult(text.Trim(), duration, requestId);
    }

    private TimeSpan ComputeDelay(int attempt, TimeSpan? retryAfter)
    {
        TimeSpan delay;
        if (retryAfter is { } serverDelay && serverDelay > TimeSpan.Zero)
        {
            // Задержку сервера не урезаем пользовательским лимитом экспоненциальной паузы.
            delay = serverDelay > TimeSpan.FromSeconds(60) ? TimeSpan.FromSeconds(60) : serverDelay;
        }
        else
        {
            var factor = Math.Pow(2, Math.Max(0, attempt - 1));
            delay = TimeSpan.FromMilliseconds(_options.BaseRetryDelay.TotalMilliseconds * factor);
            if (delay > _options.MaxRetryDelay)
            {
                delay = _options.MaxRetryDelay;
            }
        }

        return delay + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 250));
    }
}
