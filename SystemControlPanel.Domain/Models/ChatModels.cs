namespace SystemControlPanel.Domain.Models;

/// <summary>Роль автора сообщения в ленте диалога.</summary>
public enum MessageRole
{
    User,
    Assistant,
    System,
    Transcript,
}

/// <summary>Состояние генерации ответа ассистента.</summary>
public enum MessageStatus
{
    Streaming,
    Complete,
    Cancelled,
    Error,
}

/// <summary>Статистика расхода токенов, полученная от провайдера.</summary>
public sealed record TokenUsage(int PromptTokens, int CompletionTokens, int ReasoningTokens = 0, int TotalTokens = 0)
{
    /// <summary>Итоговое число токенов; если провайдер не прислал total, вычисляется по составляющим.</summary>
    public int Total => TotalTokens > 0 ? TotalTokens : PromptTokens + CompletionTokens + ReasoningTokens;
}

/// <summary>Миниатюра отправленного скриншота. Сырой кадр в историю не сохраняется.</summary>
public sealed record ScreenshotAttachment(byte[]? ThumbnailPng, int Width, int Height, long SizeBytes);

/// <summary>Сообщение диалога. Текст хранится в памяти открытым, а в SQLite — в зашифрованном виде.</summary>
public sealed class ChatMessage
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid DialogId { get; set; }
    public MessageRole Role { get; init; }
    public string Text { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public MessageStatus Status { get; set; } = MessageStatus.Complete;
    public string? Model { get; set; }
    public TokenUsage? Usage { get; set; }
    public ScreenshotAttachment? Attachment { get; set; }
    public string? Error { get; set; }

    // Метаданные распознанного фрагмента речи (только для Role == Transcript).
    public long? StartOffsetMs { get; set; }
    public int? DurationMs { get; set; }
}

/// <summary>Диалог (сессия) со списком сообщений в хронологическом порядке.</summary>
public sealed class Dialog
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Title { get; set; } = "Новый диалог";
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<ChatMessage> Messages { get; } = new();
}

/// <summary>Краткие сведения о диалоге для списка истории.</summary>
public sealed record DialogSummary(Guid Id, string Title, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int MessageCount)
{
    public string UpdatedDisplay => UpdatedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
}
