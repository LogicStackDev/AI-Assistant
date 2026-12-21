using System.Text.RegularExpressions;
using SystemControlPanel.Domain.Models;
using SystemControlPanel.Domain.Settings;

namespace SystemControlPanel.Application.Ai;

/// <summary>Собирает запросы к модели: системный промпт, контекст, шаблоны и вложения.</summary>
public sealed partial class PromptBuilder
{
    /// <summary>Вопрос по умолчанию, когда прикреплён скриншот, но текст не введён и шаблон не выбран.</summary>
    public const string ScreenshotDefaultQuestion = "Проанализируй изображение на скриншоте и ответь по существу.";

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

        var context = previousMessages
            .Where(m => m.Role is MessageRole.User or MessageRole.Assistant)
            .Where(m => m.Role == MessageRole.User || m.Status == MessageStatus.Complete)
            .Where(m => !string.IsNullOrWhiteSpace(m.Text))
            .TakeLast(Math.Clamp(settings.ContextMessages, 0, 50))
            .Select(m => new AiMessage(m.Role == MessageRole.User ? "user" : "assistant", m.Text.Trim()))
            .ToList();

        context.Add(new AiMessage("user", userText, image));
        return new AiRequest(settings.Model.Trim(), BuildSystemPrompt(settings), context, settings.ThinkingEnabled);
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
