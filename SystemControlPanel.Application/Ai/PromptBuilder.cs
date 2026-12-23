using System.Text.RegularExpressions;
using SystemControlPanel.Domain.Models;
using SystemControlPanel.Domain.Settings;

namespace SystemControlPanel.Application.Ai;

/// <summary>Собирает запросы к модели: системный промпт, контекст, шаблоны и вложения.</summary>
public sealed partial class PromptBuilder
{
    /// <summary>Вопрос по умолчанию, когда прикреплён скриншот, но текст не введён и шаблон не выбран.</summary>
    public const string ScreenshotDefaultQuestion = "Проанализируй изображение на скриншоте и ответь по существу.";

    /// <summary>Явно объясняет модели, что предыдущие реплики — это история текущего диалога, а не отдельные вопросы.</summary>
    public const string ContextInstruction =
        "Учитывай предыдущие сообщения диалога: используй их, чтобы понимать, к чему относятся местоимения, сокращения и уточнения. " +
        "Не переспрашивай то, что уже известно из истории, и не придумывай факты, которых в ней нет. " +
        "Если без дополнительных данных ответить нельзя — прямо скажи об этом.";

    /// <summary>Ограничивает домысливание деталей текущего изображения.</summary>
    public const string ImageInstruction =
        "К текущему сообщению приложено изображение. Опирайся только на то, что на нём действительно видно; " +
        "не выдумывай мелкие или неразборчивые детали. Если изображения недостаточно для ответа, прямо скажи об этом.";

    /// <summary>Не позволяет модели считать, что изображения из прошлых реплик снова приложены к запросу.</summary>
    public const string PreviousImageInstruction =
        "К некоторым предыдущим сообщениям прилагались изображения, но сами изображения в текущий запрос не включены. " +
        "Не делай вид, что видишь их; опирайся на текст предыдущих сообщений и ответов.";

    /// <summary>Формирует системный промпт с указанием языка ответа.</summary>
    public string BuildSystemPrompt(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var language = settings.ResponseLanguage switch
        {
            "ru" => "Отвечай на русском языке.",
            "en" => "Answer in English.",
            _ => "Отвечай на языке вопроса пользователя; если язык не очевиден, отвечай на русском.",
        };
        return settings.SystemPrompt.Trim() + "\n\n" + language;
    }

    /// <summary>
    /// Возвращает последние допустимые реплики для контекста, не больше <paramref name="maxMessages"/>.
    /// Системные заметки, транскрипты и незавершённые ответы исключаются. Если окно начинается
    /// с ответа ассистента без предшествующего вопроса, такой «осиротевший» ответ отбрасывается.
    /// </summary>
    public static IReadOnlyList<ChatMessage> SelectContextMessages(IEnumerable<ChatMessage> messages, int maxMessages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var limit = Math.Clamp(maxMessages, 0, 50);
        if (limit == 0)
        {
            return Array.Empty<ChatMessage>();
        }

        var eligible = messages
            .Where(m => m.Role is MessageRole.User or MessageRole.Assistant)
            .Where(m => m.Role == MessageRole.User || m.Status == MessageStatus.Complete)
            .Where(m => !string.IsNullOrWhiteSpace(m.Text))
            .ToList();
        if (eligible.Count == 0)
        {
            return Array.Empty<ChatMessage>();
        }

        var start = Math.Max(0, eligible.Count - limit);
        while (start < eligible.Count && eligible[start].Role != MessageRole.User)
        {
            start++;
        }

        return start >= eligible.Count ? Array.Empty<ChatMessage>() : eligible.GetRange(start, eligible.Count - start);
    }

    /// <summary>
    /// Строит запрос: последние N сообщений пользователя и ассистента (без системных заметок и транскриптов)
    /// плюс текущее сообщение пользователя с возможным изображением.
    /// </summary>
    public AiRequest BuildRequest(
        AppSettings settings,
        IEnumerable<ChatMessage> previousMessages,
        string userText,
        AiImage? image = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(previousMessages);

        var contextMessages = SelectContextMessages(previousMessages, settings.ContextMessages);
        var context = contextMessages
            .Select(m => new AiMessage(m.Role == MessageRole.User ? "user" : "assistant", m.Text.Trim()))
            .ToList();

        context.Add(new AiMessage("user", userText, image));

        var systemPrompt = BuildSystemPrompt(settings);
        if (contextMessages.Count > 0)
        {
            systemPrompt += "\n\n" + ContextInstruction;
        }

        if (image is not null)
        {
            systemPrompt += "\n\n" + ImageInstruction;
        }

        if (contextMessages.Any(m => m.Role == MessageRole.User && m.Attachment is not null))
        {
            systemPrompt += "\n\n" + PreviousImageInstruction;
        }

        return new AiRequest(settings.Model.Trim(), systemPrompt, context, settings.ThinkingEnabled);
    }

    /// <summary>
    /// Объединяет набранный пользователем текст, выбранный шаблон и факт наличия изображения
    /// в итоговый текст пользовательского сообщения.
    /// </summary>
    public static string ComposeUserText(string? typedText, string? templatePrompt, bool hasImage)
    {
        var typed = typedText?.Trim() ?? string.Empty;
        var template = templatePrompt?.Trim() ?? string.Empty;

        if (typed.Length > 0 && template.Length > 0)
        {
            return typed + "\n\n" + template;
        }

        if (typed.Length > 0)
        {
            return typed;
        }

        if (template.Length > 0)
        {
            return template;
        }

        return hasImage ? ScreenshotDefaultQuestion : string.Empty;
    }

    /// <summary>
    /// Формирует пользовательское сообщение по распознанному фрагменту речи. Фрагмент может быть на русском,
    /// английском или на смеси языков — модели явно указывается понимать его целиком как один запрос.
    /// </summary>
    public static string ComposeTranscriptPrompt(string? templatePrompt, string transcript)
    {
        var template = string.IsNullOrWhiteSpace(templatePrompt) ? "Ответь на вопрос из фрагмента речи." : templatePrompt.Trim();
        return template +
               "\n\nФрагмент речи может быть на русском языке, на английском или на их смеси (переключение языков даже внутри одной фразы). " +
               "Пойми его смысл целиком, воспринимай английские слова и термины как часть того же запроса и не переспрашивай из-за смены языка. " +
               "Если в записи задан вопрос или просьба — выполни её." +
               "\n\nФрагмент речи:\n\"" + transcript.Trim() + "\"";
    }

    /// <summary>Короткий заголовок диалога из первого сообщения.</summary>
    public static string MakeTitle(string? text, int maxLength = 70)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "Новый диалог";
        }

        var singleLine = WhitespaceRegex().Replace(text.Trim(), " ");
        return singleLine.Length <= maxLength ? singleLine : singleLine[..(maxLength - 1)].TrimEnd() + "…";
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
