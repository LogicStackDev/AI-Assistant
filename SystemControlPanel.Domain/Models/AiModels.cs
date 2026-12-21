namespace SystemControlPanel.Domain.Models;

/// <summary>Изображение, прикладываемое к запросу модели.</summary>
public sealed record AiImage(byte[] Data, string MimeType);

/// <summary>Сообщение запроса к модели. Изображение допустимо только у пользовательского сообщения.</summary>
public sealed record AiMessage(string Role, string Text, AiImage? Image = null);

/// <summary>Запрос к провайдеру ИИ (чат + при необходимости vision).</summary>
public sealed record AiRequest(string Model, string SystemPrompt, IReadOnlyList<AiMessage> Messages, bool EnableThinking = false);

/// <summary>Очередная порция потокового ответа модели.</summary>
public sealed record AiStreamChunk(
    string? ContentDelta = null,
    string? ReasoningDelta = null,
    TokenUsage? Usage = null,
    string? FinishReason = null);

/// <summary>Результат распознавания аудиофрагмента.</summary>
public sealed record TranscriptResult(string Text, int DurationMs, string? RequestId = null);
