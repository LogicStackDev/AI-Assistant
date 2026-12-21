namespace SystemControlPanel.Infrastructure.Ai;

/// <summary>
/// Базовый адрес DeepSeek API. Экземпляр общий для чата и ASR; обновляется при сохранении настроек.
/// Допускаются только абсолютные HTTPS-адреса.
/// </summary>
public sealed class DeepSeekEndpoint
{
    public const string DefaultBaseUrl = "https://api.deepseek.com";

    private string _baseUrl = DefaultBaseUrl;

    public string BaseUrl
    {
        get => _baseUrl;
        set
        {
            if (!TryValidate(value, out var normalized, out var error))
            {
                throw new ArgumentException(error, nameof(value));
            }

            _baseUrl = normalized;
        }
    }

    public Uri ChatCompletionsUri => new(Build("/chat/completions"));

    public Uri ModelsUri => new(Build("/models"));

    public Uri AsrUri
    {
        get
        {
            var root = _baseUrl;
            if (root.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            {
                return new Uri(root + "/tools/asr");
            }

            return new Uri(root + "/v1/tools/asr");
        }
    }

    public static bool TryValidate(string? value, out string normalized, out string error)
    {
        normalized = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(value))
        {
            error = "Адрес API не может быть пустым.";
            return false;
        }

        var candidate = value.Trim().TrimEnd('/');
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            error = "Адрес API должен быть абсолютным HTTPS-адресом, например https://api.deepseek.com.";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            error = "Адрес API не должен содержать параметры запроса или фрагмент.";
            return false;
        }

        normalized = candidate;
        return true;
    }

    private string Build(string suffix)
    {
        return _baseUrl + suffix;
    }
}
