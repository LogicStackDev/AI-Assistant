using SystemControlPanel.Domain.Models;

namespace SystemControlPanel.Domain.Abstractions;

/// <summary>Провайдер чата и vision-запросов. Реализация по умолчанию — DeepSeek API.</summary>
public interface IAiProvider
{
    /// <summary>Проверяет подключение и возвращает список доступных моделей.</summary>
    Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default);

    /// <summary>Отправляет запрос и возвращает потоковые порции ответа.</summary>
    IAsyncEnumerable<AiStreamChunk> StreamAsync(AiRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Распознавание речи (по умолчанию — DeepSeek ASR).</summary>
public interface ITranscriber
{
    Task<TranscriptResult> TranscribeAsync(AudioSegment segment, CancellationToken cancellationToken = default);
}
