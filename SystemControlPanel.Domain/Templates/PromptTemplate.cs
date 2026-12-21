namespace SystemControlPanel.Domain.Templates;

/// <summary>Шаблон запроса к модели. Встроенные шаблоны доступны только для чтения.</summary>
public sealed record PromptTemplate(string Id, string Title, string Text, bool IsBuiltIn = false);

/// <summary>Встроенный набор шаблонов запросов из ТЗ (п. 4.3).</summary>
public static class BuiltInTemplates
{
    public const string DefaultId = "answer";

    public static IReadOnlyList<PromptTemplate> All { get; } =
    [
        new(DefaultId, "Ответить на вопрос",
            "Ответь на вопрос из последнего фрагмента речи или сообщения пользователя. Если вопросов несколько — ответь на главный. " +
            "Сначала дай прямой ответ, затем при необходимости короткое пояснение.", true),
        new("explain", "Объяснить",
            "Объясни содержимое: что это, как работает и на что обратить внимание. Пиши понятно, структурированно и без лишних терминов.", true),
        new("brief", "Кратко",
            "Сформулируй краткую суть в 3–5 пунктах. Только главное, без вступления и выводов.", true),
        new("summary", "Конспект",
            "Составь структурированный конспект: ключевые тезисы, определения, важные детали и краткий вывод.", true),
        new("translate", "Перевод",
            "Переведи содержимое на русский язык, сохранив структуру и смысл. Если текст уже на русском — переведи его на английский.", true),
        new("rewrite", "Переписать",
            "Перепиши текст ясно, грамотно и кратко, сохранив исходный смысл.", true),
    ];

    /// <summary>Возвращает встроенный шаблон по идентификатору; если он не найден — шаблон «Ответить на вопрос».</summary>
    public static PromptTemplate GetOrDefault(string? id)
    {
        return All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase))
               ?? All.First(t => t.Id == DefaultId);
    }
}
