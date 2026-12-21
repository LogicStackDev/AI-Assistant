using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Errors;
using SystemControlPanel.Domain.Models;

namespace SystemControlPanel.Infrastructure.Ai;

/// <summary>
/// Клиент DeepSeek Chat Completions (формат OpenAI): потоковый текстовый ответ и vision.
/// Все ошибки преобразуются в <see cref="AiApiException"/>; содержимое запросов не логируется.
/// </summary>
public sealed class DeepSeekChatProvider : IAiProvider
{
    private static readonly Serilog.ILogger Log = Serilog.Log.ForContext<DeepSeekChatProvider>();

    private readonly HttpClient _http;
    private readonly DeepSeekEndpoint _endpoint;
    private readonly ISecretStore _secrets;
    private readonly DeepSeekClientOptions _options;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public DeepSeekChatProvider(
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
    public async Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default)
    {
        var apiKey = RequireApiKey();

        using var response = await SendWithRetryAsync(
            () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, _endpoint.ModelsUri);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                return request;
            },
            cancellationToken).ConfigureAwait(false);

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);
        var models = new List<string>();
        if (document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in data.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                {
                    var value = id.GetString();
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        models.Add(value);
                    }
                }
            }
        }

        return models;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<AiStreamChunk> StreamAsync(
        AiRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var apiKey = RequireApiKey();
        var payload = BuildPayload(request);

        using var response = await OpenStreamWithRetryAsync(apiKey, payload, cancellationToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (true)
        {
            var line = await ReadLineWithIdleTimeoutAsync(reader, cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                yield break;
            }

            if (line.Length == 0 || line[0] == ':')
            {
                continue;
            }

            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            var data = line[5..].Trim();
            if (data.Length == 0)
            {
                continue;
            }

            if (string.Equals(data, "[DONE]", StringComparison.Ordinal))
            {
                yield break;
            }

            AiStreamChunk? chunk;
            try
            {
                chunk = ParseChunk(data);
            }
            catch (JsonException ex)
            {
                throw new AiApiException(
                    AiErrorKind.Unknown,
                    "Сервис прислал некорректный потоковый ответ.",
                    innerException: ex);
            }

            if (chunk is not null)
            {
                yield return chunk;
            }
        }
    }

    private string RequireApiKey()
    {
        var key = _secrets.GetApiKey();
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new AiApiException(AiErrorKind.MissingApiKey, "Ключ API не указан.");
        }

        return key.Trim();
    }

    private static string BuildPayload(AiRequest request)
    {
        var messages = new JsonArray();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            messages.Add(new JsonObject
            {
                ["role"] = "system",
                ["content"] = request.SystemPrompt,
            });
        }

        foreach (var message in request.Messages)
        {
            var item = new JsonObject { ["role"] = message.Role };
            if (message.Image is { } image)
            {
                var parts = new JsonArray();
                if (!string.IsNullOrEmpty(message.Text))
                {
                    parts.Add(new JsonObject { ["type"] = "text", ["text"] = message.Text });
                }

                var dataUrl = $"data:{image.MimeType};base64,{Convert.ToBase64String(image.Data)}";
                parts.Add(new JsonObject
                {
                    ["type"] = "image_url",
                    ["image_url"] = new JsonObject { ["url"] = dataUrl },
                });
                item["content"] = parts;
            }
            else
            {
                item["content"] = message.Text;
            }

            messages.Add(item);
        }

        var payload = new JsonObject
        {
            ["model"] = request.Model,
            ["messages"] = messages,
            ["stream"] = true,
            ["stream_options"] = new JsonObject { ["include_usage"] = true },
        };

        if (request.EnableThinking)
        {
            payload["thinking"] = new JsonObject { ["type"] = "enabled" };
            payload["reasoning_effort"] = "high";
        }

        return payload.ToJsonString();
    }

    private async Task<HttpResponseMessage> OpenStreamWithRetryAsync(string apiKey, string payload, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint.ChatCompletionsUri)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(_options.ConnectTimeout);

                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new AiApiException(AiErrorKind.Timeout, "Сервис ИИ не ответил вовремя.");
                }
                catch (HttpRequestException ex)
                {
                    throw new AiApiException(AiErrorKind.Network, "Не удалось связаться с сервисом ИИ.", innerException: ex);
                }

                if (response.IsSuccessStatusCode)
                {
                    return response;
                }

                using (response)
                {
                    var error = await CreateErrorAsync(response, cancellationToken).ConfigureAwait(false);
                    throw error;
                }
            }
            catch (AiApiException ex) when (ex.IsTransient && attempt < _options.MaxAttempts)
            {
                var delay = ComputeDelay(attempt, ex.RetryAfter);
                Log.Warning(
                    "DeepSeek stream request failed (attempt {Attempt}/{MaxAttempts}): {Kind}, HTTP {Status}, requestId {RequestId}, retry in {DelayMs} ms",
                    attempt, _options.MaxAttempts, ex.Kind, ex.StatusCode, ex.RequestId, (int)delay.TotalMilliseconds);
                await _delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<HttpResponseMessage> SendWithRetryAsync(Func<HttpRequestMessage> requestFactory, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var request = requestFactory();
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(_options.ConnectTimeout);

                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new AiApiException(AiErrorKind.Timeout, "Сервис ИИ не ответил вовремя.");
                }
                catch (HttpRequestException ex)
                {
                    throw new AiApiException(AiErrorKind.Network, "Не удалось связаться с сервисом ИИ.", innerException: ex);
                }

                if (response.IsSuccessStatusCode)
                {
                    return response;
                }

                using (response)
                {
                    var error = await CreateErrorAsync(response, cancellationToken).ConfigureAwait(false);
                    throw error;
                }
            }
            catch (AiApiException ex) when (ex.IsTransient && attempt < _options.MaxAttempts)
            {
                var delay = ComputeDelay(attempt, ex.RetryAfter);
                Log.Warning(
                    "DeepSeek request failed (attempt {Attempt}/{MaxAttempts}): {Kind}, HTTP {Status}, requestId {RequestId}, retry in {DelayMs} ms",
                    attempt, _options.MaxAttempts, ex.Kind, ex.StatusCode, ex.RequestId, (int)delay.TotalMilliseconds);
                await _delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<AiApiException> CreateErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var statusCode = (int)response.StatusCode;
        string body;
        try
        {
            using var bodyCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            bodyCts.CancelAfter(_options.ErrorBodyTimeout);
            body = await response.Content.ReadAsStringAsync(bodyCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            body = string.Empty;
        }
        catch (HttpRequestException)
        {
            body = string.Empty;
        }

        return DeepSeekErrorMapper.FromResponse(statusCode, body, response);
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

    private async Task<string?> ReadLineWithIdleTimeoutAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        idleCts.CancelAfter(_options.IdleTimeout);
        try
        {
            return await reader.ReadLineAsync(idleCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AiApiException(AiErrorKind.Timeout, "Сервис ИИ перестал присылать ответ.");
        }
        catch (IOException ex)
        {
            throw new AiApiException(AiErrorKind.Network, "Соединение с сервисом ИИ прервано.", innerException: ex);
        }
    }

    private static AiStreamChunk? ParseChunk(string data)
    {
        using var document = JsonDocument.Parse(data);
        var root = document.RootElement;

        string? content = null;
        string? reasoning = null;
        string? finishReason = null;
        TokenUsage? usage = null;

        if (root.TryGetProperty("usage", out var usageElement) && usageElement.ValueKind == JsonValueKind.Object)
        {
            usage = ParseUsage(usageElement);
        }

        if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
        {
            var first = choices[0];
            if (first.TryGetProperty("finish_reason", out var finish) && finish.ValueKind == JsonValueKind.String)
            {
                finishReason = finish.GetString();
            }

            if (first.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
            {
                if (delta.TryGetProperty("content", out var contentElement) && contentElement.ValueKind == JsonValueKind.String)
                {
                    content = contentElement.GetString();
                }

                if (delta.TryGetProperty("reasoning_content", out var reasoningElement) && reasoningElement.ValueKind == JsonValueKind.String)
                {
                    reasoning = reasoningElement.GetString();
                }
            }
        }

        if (content is null && reasoning is null && usage is null && finishReason is null)
        {
            return null;
        }

        return new AiStreamChunk(content, reasoning, usage, finishReason);
    }

    private static TokenUsage ParseUsage(JsonElement usage)
    {
        var prompt = GetInt(usage, "prompt_tokens");
        var completion = GetInt(usage, "completion_tokens");
        var total = GetInt(usage, "total_tokens");
        var reasoning = 0;
        if (usage.TryGetProperty("completion_tokens_details", out var details) && details.ValueKind == JsonValueKind.Object)
        {
            reasoning = GetInt(details, "reasoning_tokens");
        }

        return new TokenUsage(prompt, completion, reasoning, total);
    }

    private static int GetInt(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var result)
            ? result
            : 0;
    }
}
