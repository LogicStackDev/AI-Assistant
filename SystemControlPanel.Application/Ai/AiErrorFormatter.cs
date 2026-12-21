using SystemControlPanel.Domain.Errors;

namespace SystemControlPanel.Application.Ai;

/// <summary>Преобразует ошибки сервисов ИИ в понятные пользователю сообщения на русском языке.</summary>
public static class AiErrorFormatter
{
    public static string ToUserMessage(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception is AiApiException api)
        {
            return api.Kind switch
            {
                AiErrorKind.MissingApiKey => "Ключ API не указан. Откройте настройки и сохраните ключ.",
                AiErrorKind.Unauthorized => "Ключ API не принят. Проверьте ключ в настройках.",
                AiErrorKind.InsufficientBalance => "Недостаточно средств или исчерпана квота у провайдера.",
                AiErrorKind.InvalidRequest => "Запрос отклонён провайдером. " + Shorten(api.Message),
                AiErrorKind.PayloadTooLarge => "Вложение слишком большое для отправки. Уменьшите изображение или длину аудиофрагмента.",
                AiErrorKind.RateLimited => "Слишком много запросов к сервису ИИ. Подождите несколько секунд и повторите.",
                AiErrorKind.ServerError => "Сервис ИИ временно недоступен. Попробуйте повторить запрос позже.",
                AiErrorKind.Network => "Нет связи с сервисом ИИ. Проверьте подключение к интернету и повторите попытку.",
                AiErrorKind.Timeout => "Сервис ИИ не ответил вовремя. Попробуйте повторить запрос.",
                AiErrorKind.Cancelled => "Запрос отменён.",
                _ => "Не удалось получить ответ от сервиса ИИ: " + Shorten(api.Message),
            };
        }

        if (exception is OperationCanceledException)
        {
            return "Запрос отменён.";
        }

        return "Непредвиденная ошибка: " + Shorten(exception.Message);
    }

    private static string Shorten(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "Повторите попытку позже.";
        }

        var line = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return line.Length <= 180 ? line : line[..180] + "…";
    }
}
