namespace SystemControlPanel.Domain.Errors;

/// <summary>Категория ошибки обращения к внешнему сервису ИИ.</summary>
public enum AiErrorKind
{
    MissingApiKey,
    InvalidRequest,
    Unauthorized,
    InsufficientBalance,
    PayloadTooLarge,
    RateLimited,
    ServerError,
    Network,
    Timeout,
    Cancelled,
    Unknown,
}

/// <summary>
/// Типизированная ошибка провайдера ИИ. Содержит только безопасные для логов метаданные:
/// категорию, HTTP-статус, request-id и при необходимости задержку повтора.
/// </summary>
public sealed class AiApiException : Exception
{
    public AiApiException(
        AiErrorKind kind,
        string message,
        int? statusCode = null,
        string? requestId = null,
        TimeSpan? retryAfter = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
        StatusCode = statusCode;
        RequestId = requestId;
        RetryAfter = retryAfter;
    }

    public AiErrorKind Kind { get; }
    public int? StatusCode { get; }
    public string? RequestId { get; }
    public TimeSpan? RetryAfter { get; }

    /// <summary>Имеет ли смысл повторять запрос (временные ошибки).</summary>
    public bool IsTransient => Kind is AiErrorKind.RateLimited or AiErrorKind.ServerError or AiErrorKind.Network or AiErrorKind.Timeout;
}
