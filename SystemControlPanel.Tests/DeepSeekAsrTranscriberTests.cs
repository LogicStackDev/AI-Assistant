using System.Net;
using System.Net.Http;
using System.Text;
using SystemControlPanel.Domain.Errors;
using SystemControlPanel.Domain.Models;
using SystemControlPanel.Infrastructure.Ai;

namespace SystemControlPanel.Tests;

public sealed class DeepSeekAsrTranscriberTests
{
    private static AudioSegment CreateSegment()
    {
        return new AudioSegment(new byte[] { 0x52, 0x49, 0x46, 0x46, 0x00, 0x01, 0x02, 0x03 }, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1.2));
    }

    private static DeepSeekAsrTranscriber CreateProvider(StubHttpMessageHandler handler, List<TimeSpan>? delays = null)
    {
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        return new DeepSeekAsrTranscriber(
            http,
            new DeepSeekEndpoint(),
            new InMemorySecretStore("sk-asr"),
            new DeepSeekClientOptions { BaseRetryDelay = TimeSpan.FromMilliseconds(1), MaxRetryDelay = TimeSpan.FromMilliseconds(5) },
            (delay, _) =>
            {
                delays?.Add(delay);
                return Task.CompletedTask;
            });
    }

    [Fact]
    public async Task TranscribeAsync_SendsMultipartAudioAndParsesResult()
    {
        var handler = new StubHttpMessageHandler((_, _) => HttpTestResponses.Json(
            HttpStatusCode.OK,
            """{"request_id":"req-1","text":"  Привет, мир  ","duration_ms":1200}"""));
        var provider = CreateProvider(handler);

        var result = await provider.TranscribeAsync(CreateSegment());

        Assert.Equal("Привет, мир", result.Text);
        Assert.Equal(1200, result.DurationMs);
        Assert.Equal("req-1", result.RequestId);
        Assert.Equal(1, handler.CallCount);
        Assert.Equal("https://api.deepseek.com/v1/tools/asr", handler.Uris[0]!.ToString());
        Assert.Equal("Bearer sk-asr", handler.Authorizations[0]);
        Assert.StartsWith("multipart/form-data", handler.ContentTypes[0]);
        Assert.Contains("name=file", handler.Bodies[0]);
        Assert.Contains("filename=segment.wav", handler.Bodies[0]);
        Assert.Contains("Content-Type: audio/wav", handler.Bodies[0]);
    }

    [Fact]
    public async Task TranscribeAsync_RetriesRateLimitAndReturnsSecondResult()
    {
        var delays = new List<TimeSpan>();
        var handler = new StubHttpMessageHandler((_, call) =>
        {
            if (call == 1)
            {
                return HttpTestResponses.Error((HttpStatusCode)429, "slow down");
            }

            return HttpTestResponses.Json(HttpStatusCode.OK, """{"request_id":"req-2","text":"Готово","duration_ms":900}""");
        });
        var provider = CreateProvider(handler, delays);

        var result = await provider.TranscribeAsync(CreateSegment());

        Assert.Equal("Готово", result.Text);
        Assert.Equal(2, handler.CallCount);
        Assert.Single(delays);
    }

    [Fact]
    public async Task TranscribeAsync_InsufficientBalanceIsNotRetried()
    {
        var handler = new StubHttpMessageHandler((_, _) => HttpTestResponses.Error(HttpStatusCode.PaymentRequired, "no balance"));
        var provider = CreateProvider(handler);

        var exception = await Assert.ThrowsAsync<AiApiException>(() => provider.TranscribeAsync(CreateSegment()));

        Assert.Equal(AiErrorKind.InsufficientBalance, exception.Kind);
        Assert.Equal(402, exception.StatusCode);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task TranscribeAsync_MissingKeyDoesNotCallHttp()
    {
        var handler = new StubHttpMessageHandler((_, _) => HttpTestResponses.Json(HttpStatusCode.OK, """{"text":"x"}"""));
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var provider = new DeepSeekAsrTranscriber(http, new DeepSeekEndpoint(), new InMemorySecretStore(null));

        var exception = await Assert.ThrowsAsync<AiApiException>(() => provider.TranscribeAsync(CreateSegment()));

        Assert.Equal(AiErrorKind.MissingApiKey, exception.Kind);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public void Endpoint_BuildsAsrUrlForBaseWithAndWithoutV1()
    {
        var endpoint = new DeepSeekEndpoint();
        Assert.Equal("https://api.deepseek.com/v1/tools/asr", endpoint.AsrUri.ToString());

        endpoint.BaseUrl = "https://api.deepseek.com/v1/";
        Assert.Equal("https://api.deepseek.com/v1/tools/asr", endpoint.AsrUri.ToString());
        Assert.Equal("https://api.deepseek.com/v1/chat/completions", endpoint.ChatCompletionsUri.ToString());
    }

    [Fact]
    public void Endpoint_RejectsNonHttpsAndEmptyValues()
    {
        Assert.False(DeepSeekEndpoint.TryValidate("http://api.deepseek.com", out _, out _));
        Assert.False(DeepSeekEndpoint.TryValidate("not-a-url", out _, out _));
        Assert.False(DeepSeekEndpoint.TryValidate("  ", out _, out _));
        Assert.False(DeepSeekEndpoint.TryValidate("https://api.deepseek.com/?x=1", out _, out _));
        Assert.True(DeepSeekEndpoint.TryValidate("https://api.deepseek.com/", out var normalized, out _));
        Assert.Equal("https://api.deepseek.com", normalized);
    }
}
