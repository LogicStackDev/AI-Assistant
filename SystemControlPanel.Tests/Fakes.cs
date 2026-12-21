using System.Net;
using System.Net.Http;
using SystemControlPanel.Domain.Abstractions;

namespace SystemControlPanel.Tests;

internal sealed class InMemorySecretStore(string? apiKey = null) : ISecretStore
{
    private string? _apiKey = apiKey;

    public string? GetApiKey() => _apiKey;

    public void SetApiKey(string value) => _apiKey = value;

    public void DeleteApiKey() => _apiKey = null;
}

internal sealed class StubHttpMessageHandler(Func<HttpRequestMessage, int, HttpResponseMessage> responder) : HttpMessageHandler
{
    public int CallCount { get; private set; }
    public List<Uri?> Uris { get; } = new();
    public List<string?> Authorizations { get; } = new();
    public List<string?> ContentTypes { get; } = new();
    public List<string> Bodies { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        CallCount++;
        var call = CallCount;
        Uris.Add(request.RequestUri);
        Authorizations.Add(request.Headers.Authorization?.ToString());
        if (request.Content is null)
        {
            ContentTypes.Add(null);
            Bodies.Add(string.Empty);
        }
        else
        {
            ContentTypes.Add(request.Content.Headers.ContentType?.MediaType);
            Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        }

        return responder(request, call);
    }
}

internal static class HttpTestResponses
{
    public static HttpResponseMessage Sse(params string[] dataPayloads)
    {
        var body = string.Join("\n\n", dataPayloads.Select(d => "data: " + d)) + "\n\ndata: [DONE]\n\n";
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "text/event-stream"),
        };
    }

    public static HttpResponseMessage Json(HttpStatusCode status, string json)
    {
        return new HttpResponseMessage(status)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
        };
    }

    public static HttpResponseMessage Error(HttpStatusCode status, string message)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { error = new { message } });
        return Json(status, json);
    }
}
