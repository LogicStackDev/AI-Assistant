using SystemControlPanel.Application.Ai;
using SystemControlPanel.Domain.Models;
using SystemControlPanel.Domain.Settings;

namespace SystemControlPanel.Tests;

public sealed class PromptBuilderTests
{
    private readonly PromptBuilder _builder = new();

    [Fact]
    public void BuildRequest_LimitsContextAndExcludesSystemTranscriptsAndIncompleteAssistant()
    {
        var settings = new AppSettings { ContextMessages = 3, Model = "deepseek-flash", ResponseLanguage = "ru" };
        var messages = new List<ChatMessage>
        {
            new() { Role = MessageRole.User, Text = "старое сообщение" },
            new() { Role = MessageRole.Assistant, Text = "старый ответ", Status = MessageStatus.Complete },
            new() { Role = MessageRole.System, Text = "заметка" },
            new() { Role = MessageRole.Transcript, Text = "распознанная речь" },
            new() { Role = MessageRole.User, Text = "вопрос 1" },
            new() { Role = MessageRole.Assistant, Text = "ответ 1", Status = MessageStatus.Complete },
            new() { Role = MessageRole.Assistant, Text = "ошибка", Status = MessageStatus.Error },
            new() { Role = MessageRole.User, Text = "вопрос 2" },
        };

        var request = _builder.BuildRequest(settings, messages, "текущий вопрос", new AiImage(new byte[] { 9 }, "image/png"));

        Assert.Equal("deepseek-flash", request.Model);
        Assert.Contains("Отвечай на русском языке.", request.SystemPrompt);
        Assert.Equal(4, request.Messages.Count); // 3 последних из истории + текущее сообщение
        Assert.Equal(new[] { "вопрос 1", "ответ 1", "вопрос 2", "текущий вопрос" }, request.Messages.Select(m => m.Text));
        Assert.Equal(new[] { "user", "assistant", "user", "user" }, request.Messages.Select(m => m.Role));
        Assert.Null(request.Messages[0].Image);
        Assert.NotNull(request.Messages[^1].Image);
        Assert.Equal("image/png", request.Messages[^1].Image!.MimeType);
    }

    [Fact]
    public void BuildRequest_ZeroContextSendsOnlyCurrentQuestion()
    {
        var settings = new AppSettings { ContextMessages = 0 };
        var messages = new List<ChatMessage> { new() { Role = MessageRole.User, Text = "старое" } };

        var request = _builder.BuildRequest(settings, messages, "новый вопрос");

        var message = Assert.Single(request.Messages);
        Assert.Equal("новый вопрос", message.Text);
        Assert.Equal("user", message.Role);
    }

    [Fact]
    public void BuildRequest_DropsOrphanedAssistantAnswerAtStartOfContextWindow()
    {
        var settings = new AppSettings { ContextMessages = 3, ResponseLanguage = "ru" };
        var messages = new List<ChatMessage>
        {
            new() { Role = MessageRole.User, Text = "вопрос 1" },
            new() { Role = MessageRole.Assistant, Text = "ответ 1", Status = MessageStatus.Complete },
            new() { Role = MessageRole.User, Text = "вопрос 2" },
            new() { Role = MessageRole.Assistant, Text = "ответ 2", Status = MessageStatus.Complete },
        };

        var request = _builder.BuildRequest(settings, messages, "текущий вопрос");

        Assert.Equal(new[] { "вопрос 2", "ответ 2", "текущий вопрос" }, request.Messages.Select(m => m.Text));
        Assert.Equal(new[] { "user", "assistant", "user" }, request.Messages.Select(m => m.Role));
        Assert.Contains(PromptBuilder.ContextInstruction, request.SystemPrompt);
    }

    [Fact]
    public void BuildRequest_ExplainsCurrentAndPreviousImagesSeparately()
    {
        var settings = new AppSettings { ContextMessages = 5 };
        var messages = new List<ChatMessage>
        {
            new()
            {
                Role = MessageRole.User,
                Text = "Что на этом изображении?",
                Attachment = new ScreenshotAttachment(new byte[] { 1 }, 100, 100, 1234),
            },
            new() { Role = MessageRole.Assistant, Text = "На нём график.", Status = MessageStatus.Complete },
        };

        var request = _builder.BuildRequest(
            settings,
            messages,
            "А теперь текущее?",
            new AiImage(new byte[] { 9 }, "image/png"));

        Assert.Contains(PromptBuilder.ContextInstruction, request.SystemPrompt);
        Assert.Contains(PromptBuilder.ImageInstruction, request.SystemPrompt);
        Assert.Contains(PromptBuilder.PreviousImageInstruction, request.SystemPrompt);
        Assert.Equal(new[] { "Что на этом изображении?", "На нём график.", "А теперь текущее?" }, request.Messages.Select(m => m.Text));
        Assert.NotNull(request.Messages[^1].Image);
    }

    [Theory]
    [InlineData("что тут?", "Объясни.", true, "что тут?\n\nОбъясни.")]
    [InlineData("что тут?", null, false, "что тут?")]
    [InlineData(null, "Объясни.", false, "Объясни.")]
    [InlineData("   ", null, true, PromptBuilder.ScreenshotDefaultQuestion)]
    [InlineData(null, null, false, "")]
    public void ComposeUserText_CombinesTypedTextTemplateAndImage(string? typed, string? template, bool hasImage, string expected)
    {
        Assert.Equal(expected, PromptBuilder.ComposeUserText(typed, template, hasImage));
    }

    [Fact]
    public void ComposeTranscriptPrompt_IncludesTemplateAndTranscript()
    {
        var prompt = PromptBuilder.ComposeTranscriptPrompt("Ответь кратко.", "  Как дела?  ");

        Assert.Contains("Ответь кратко.", prompt);
        Assert.Contains("Фрагмент речи:", prompt);
        Assert.Contains("\"Как дела?\"", prompt);
        Assert.Contains("на русском языке", prompt);
        Assert.Contains("на английском", prompt);
        Assert.Contains("на их смеси", prompt);
        Assert.Contains("как часть того же запроса", prompt);
    }

    [Fact]
    public void MakeTitle_CollapsesWhitespaceAndTruncates()
    {
        Assert.Equal("Новый диалог", PromptBuilder.MakeTitle("   "));
        Assert.Equal("Привет мир", PromptBuilder.MakeTitle("  Привет\n\tмир  "));

        var title = PromptBuilder.MakeTitle(new string('а', 100));
        Assert.Equal(70, title.Length);
        Assert.EndsWith("…", title);
    }

    [Fact]
    public void BuildSystemPrompt_AppendsLanguageDirective()
    {
        var settings = new AppSettings { ResponseLanguage = "en", SystemPrompt = "Base prompt." };

        var prompt = _builder.BuildSystemPrompt(settings);

        Assert.StartsWith("Base prompt.", prompt);
        Assert.Contains("Answer in English.", prompt);
    }
}
