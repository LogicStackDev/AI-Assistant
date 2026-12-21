using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using SystemControlPanel.Domain.Errors;
using SystemControlPanel.Domain.Models;
using SystemControlPanel.Infrastructure.Ai;

namespace SystemControlPanel.Tests;

public sealed class DeepSeekChatProviderTests
{
    private static DeepSeekChatProvider CreateProvider(
        StubHttpMessageHandler handler,
        string? apiKey = "sk-test",
        DeepSeekClientOptions? options = null,
        List<TimeSpan>? delays = null)
    {
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        options ??= new DeepSeekClientOptions
        {
            BaseRetryDelay = TimeSpan.FromMilliseconds(1),
            MaxRetryDelay = TimeSpan.FromMilliseconds(5),
        };
        return new DeepSeekChatProvider(
            http,
            new DeepSeekEndpoint(),
            new InMemorySecretStore(apiKey),
            options,
            (delay, _) =>
            {
                delays?.Add(delay);
                return Task.CompletedTask;
            });
    }

    private static AiRequest CreateVisionRequest()
    {
        return new AiRequest(
            "deepseek-flash",
            "Ты — ассистент.",
            new[]
            {
                new AiMessage("user", "Что на экране?", new AiImage(new byte[] { 1, 2, 3, 4 }, "image/png")),
            });
    }

    [Fact]
    public async Task StreamAsync_SendsVisionRequestAndParsesContentAndUsage()
    {
        var handler = new StubHttpMessageHandler((_, _) => HttpTestResponses.Sse(
            """{"choices":[{"delta":{"content":"Привет"}}]}""",
            """{"choices":[{"delta":{"content":", мир"}}]}""",
            """{"choices":[{"delta":{},"finish_reason":"stop"}]}""",
            """{"choices":[],"usage":{"prompt_tokens":10,"completion_tokens":4,"total_tokens":14}}"""));
        var provider = CreateProvider(handler);

        var chunks = new List<AiStreamChunk>();
        await foreach (var chunk in provider.StreamAsync(CreateVisionRequest()))
        {
            chunks.Add(chunk);
        }

        Assert.Equal("Привет, мир", string.Concat(chunks.Select(c => c.ContentDelta)));
        var usage = Assert.Single(chunks, c => c.Usage is not null).Usage!;
        Assert.Equal(10, usage.PromptTokens);
        Assert.Equal(4, usage.CompletionTokens);
        Assert.Equal(14, usage.Total);
        Assert.Equal("stop", chunks.Last(c => c.FinishReason is not null).FinishReason);

        Assert.Equal(1, handler.CallCount);
        Assert.Equal("https://api.deepseek.com/chat/completions", handler.Uris[0]!.ToString());
        Assert.Equal("Bearer sk-test", handler.Authorizations[0]);

        using var document = JsonDocument.Parse(handler.Bodies[0]);
        var root = document.RootElement;
        Assert.Equal("deepseek-flash", root.GetProperty("model").GetString());
        Assert.True(root.GetProperty("stream").GetBoolean());
        Assert.True(root.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
        var messages = root.GetProperty("messages");
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        var user = messages[messages.GetArrayLength() - 1];
        Assert.Equal("user", user.GetProperty("role").GetString());
        var parts = user.GetProperty("content");
        Assert.Equal("text", parts[0].GetProperty("type").GetString());
        Assert.Equal("image_url", parts[1].GetProperty("type").GetString());
        var url = parts[1].GetProperty("image_url").GetProperty("url").GetString();
        Assert.StartsWith("data:image/png;base64,", url);
        Assert.Equal(Convert.ToBase64String(new byte[] { 1, 2, 3, 4 }), url!.Split(',')[1]);
    }

    [Fact]
    public async Task GetModelsAsync_RateLimitExposesRetryAfterDelay()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var response = HttpTestResponses.Error((HttpStatusCode)429, "slow down");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(2));
            return response;
        });
        var provider = CreateProvider(handler, options: new DeepSeekClientOptions
        {
            MaxAttempts = 1,
            BaseRetryDelay = TimeSpan.FromMilliseconds(1),
            MaxRetryDelay = TimeSpan.FromMilliseconds(5),
        });

        var exception = await Assert.ThrowsAsync<AiApiException>(() => provider.GetModelsAsync());

        Assert.Equal(AiErrorKind.RateLimited, exception.Kind);
        Assert.Equal(TimeSpan.FromSeconds(2), exception.RetryAfter);
    }

    [Fact]
    public async Task StreamAsync_IncludesThinkingParametersWhenEnabled()
    {
        var handler = new StubHttpMessageHandler((_, _) => HttpTestResponses.Sse("""{"choices":[{"delta":{"content":"ok"}}]}"""));
        var provider = CreateProvider(handler);
        var request = new AiRequest("deepseek-v4-pro", "sys", new[] { new AiMessage("user", "hi") }, EnableThinking: true);

        await foreach (var _ in provider.StreamAsync(request))
        {
        }

        using var document = JsonDocument.Parse(handler.Bodies[0]);
        Assert.Equal("enabled", document.RootElement.GetProperty("thinking").GetProperty("type").GetString());
        Assert.Equal("high", document.RootElement.GetProperty("reasoning_effort").GetString());
    }

    [Fact]
    public async Task StreamAsync_RetriesOn429AndHonorsRetryAfter()
    {
        var delays = new List<TimeSpan>();
        var handler = new StubHttpMessageHandler((_, call) =>
        {
            if (call == 1)
            {
                var response = HttpTestResponses.Error((HttpStatusCode)429, "rate limited");
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
                return response;
            }

            return HttpTestResponses.Sse("""{"choices":[{"delta":{"content":"Готово"}}]}""");
        });
        var provider = CreateProvider(handler, delays: delays);

        var text = string.Empty;
        await foreach (var chunk in provider.StreamAsync(CreateVisionRequest()))
        {
            text += chunk.ContentDelta;
        }

        Assert.Equal("Готово", text);
        Assert.Equal(2, handler.CallCount);
        var delay = Assert.Single(delays);
        Assert.InRange(delay, TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(1300));
    }

    [Fact]
    public async Task GetModelsAsync_UnauthorizedThrowsWithoutRetry()
    {
        var handler = new StubHttpMessageHandler((_, _) => HttpTestResponses.Error(HttpStatusCode.Unauthorized, "invalid key"));
        var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<AiApiException>(() => provider.GetModelsAsync());

        Assert.Equal(AiErrorKind.Unauthorized, exception.Kind);
        Assert.Equal(401, exception.StatusCode);
        Assert.False(exception.IsTransient);
        Assert.Equal(1, handler.CallCount);
        Assert.Equal("https://api.deepseek.com/models", handler.Uris[0]!.ToString());
    }

    [Fact]
    public async Task GetModelsAsync_ParsesModelIds()
    {
        var handler = new StubHttpMessageHandler((_, _) => HttpTestResponses.Json(
            HttpStatusCode.OK,
            """{"object":"list","data":[{"id":"deepseek-flash"},{"id":"deepseek-v4-pro"}]}"""));
        var provider = CreateProvider(handler);

        var models = await provider.GetModelsAsync();

        Assert.Equal(new[] { "deepseek-flash", "deepseek-v4-pro" }, models);
    }

    [Fact]
    public async Task StreamAsync_ServerErrorsRetriedThenMapped()
    {
        var handler = new StubHttpMessageHandler((_, _) => HttpTestResponses.Error(HttpStatusCode.InternalServerError, "boom"));
        var provider = CreateProvider(handler, options: new DeepSeekClientOptions
        {
            MaxAttempts = 3,
            BaseRetryDelay = TimeSpan.FromMilliseconds(1),
            MaxRetryDelay = TimeSpan.FromMilliseconds(5),
        });

        var exception = await Assert.ThrowsAsync<AiApiException>(async () =>
        {
            await foreach (var _ in provider.StreamAsync(CreateVisionRequest()))
            {
            }
        });

        Assert.Equal(AiErrorKind.ServerError, exception.Kind);
        Assert.Equal(500, exception.StatusCode);
        Assert.Equal(3, handler.CallCount);
        Assert.All(handler.Bodies, body => Assert.Contains("\"stream\":true", body));
    }

    [Fact]
    public async Task StreamAsync_MissingApiKeyDoesNotCallHttp()
    {
        var handler = new StubHttpMessageHandler((_, _) => HttpTestResponses.Sse("""{"choices":[{"delta":{"content":"x"}}]}"""));
        var provider = CreateProvider(handler, apiKey: null);

        var exception = await Assert.ThrowsAsync<AiApiException>(async () =>
        {
            await foreach (var _ in provider.StreamAsync(CreateVisionRequest()))
            {
            }
        });

        Assert.Equal(AiErrorKind.MissingApiKey, exception.Kind);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task StreamAsync_InvalidRequestIsNotRetried()
    {
        var handler = new StubHttpMessageHandler((_, _) => HttpTestResponses.Error(HttpStatusCode.BadRequest, "bad request details"));
        var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<AiApiException>(async () =>
        {
            await foreach (var _ in provider.StreamAsync(CreateVisionRequest()))
            {
            }
        });

        Assert.Equal(AiErrorKind.InvalidRequest, exception.Kind);
        Assert.Contains("bad request details", exception.Message);
        Assert.Equal(1, handler.CallCount);
    }
}
