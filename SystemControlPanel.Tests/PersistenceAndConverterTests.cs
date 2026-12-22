using System.Buffers.Binary;
using System.IO;
using System.Net;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Errors;
using SystemControlPanel.Domain.Models;
using SystemControlPanel.Domain.Settings;
using SystemControlPanel.Infrastructure.Audio;
using SystemControlPanel.Infrastructure.Persistence;
using NAudio.Wave;

namespace SystemControlPanel.Tests;

public sealed class JsonSettingsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "scp-tests-" + Guid.NewGuid().ToString("N"));

    public JsonSettingsStoreTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public async Task LoadAsync_MissingFileReturnsDefaults()
    {
        var store = new JsonSettingsStore(Path.Combine(_directory, "settings.json"));

        var settings = await store.LoadAsync();

        Assert.Equal("deepseek-flash", settings.Model);
        Assert.Equal("https://api.deepseek.com", settings.BaseUrl);
        Assert.Equal("Ctrl+Shift+Alt+1", settings.HotkeyScreenshot);
        Assert.Equal("Ctrl+Alt+Up", settings.HotkeyScrollUp);
        Assert.Equal("Ctrl+Alt+Down", settings.HotkeyScrollDown);
        Assert.Equal(AudioSourceKind.Both, settings.AudioSource);
        Assert.Equal(110, settings.MaxSegmentSeconds);
        Assert.Equal(5000, settings.SilenceTimeoutMs);
        Assert.True(settings.Topmost);
        Assert.True(settings.AutoAnswer);
    }

    [Fact]
    public async Task SaveAndLoad_RoundTripsAllUserSettings()
    {
        var path = Path.Combine(_directory, "nested", "settings.json");
        var store = new JsonSettingsStore(path);
        var settings = new AppSettings
        {
            BaseUrl = "https://gateway.example.test/v1/",
            Model = "deepseek-v4-pro",
            ThinkingEnabled = true,
            ContextMessages = 7,
            CaptureMode = CaptureMode.Region,
            CaptureMaxLongSide = 2560,
            AudioSource = AudioSourceKind.Both,
            MaxSegmentSeconds = 45,
            VadThreshold = 0.03,
            AutoAnswer = true,
            HotkeyScreenshot = "Ctrl+Shift+S",
            HotkeyScrollUp = "Ctrl+Alt+PageUp",
            HotkeyScrollDown = "Ctrl+Alt+PageDown",
            ChatFontSize = 15.5,
            WindowOpacity = 0.8,
            HistoryRetentionDays = 7,
            StoreThumbnails = false,
            FirstRunCompleted = true,
            CustomTemplates = new List<SystemControlPanel.Domain.Templates.PromptTemplate>
            {
                new("custom-1", "Мой шаблон", "Сделай кратко.", false),
            },
        };

        await store.SaveAsync(settings);
        var loaded = await new JsonSettingsStore(path).LoadAsync();

        Assert.Equal("https://gateway.example.test/v1", loaded.BaseUrl);
        Assert.Equal("deepseek-v4-pro", loaded.Model);
        Assert.True(loaded.ThinkingEnabled);
        Assert.Equal(7, loaded.ContextMessages);
        Assert.Equal(CaptureMode.Region, loaded.CaptureMode);
        Assert.Equal(2560, loaded.CaptureMaxLongSide);
        Assert.Equal(AudioSourceKind.Both, loaded.AudioSource);
        Assert.Equal(45, loaded.MaxSegmentSeconds);
        Assert.Equal(0.03, loaded.VadThreshold, 3);
        Assert.True(loaded.AutoAnswer);
        Assert.Equal("Ctrl+Shift+S", loaded.HotkeyScreenshot);
        Assert.Equal("Ctrl+Alt+PageUp", loaded.HotkeyScrollUp);
        Assert.Equal("Ctrl+Alt+PageDown", loaded.HotkeyScrollDown);
        Assert.Equal(15.5, loaded.ChatFontSize);
        Assert.Equal(0.8, loaded.WindowOpacity);
        Assert.Equal(7, loaded.HistoryRetentionDays);
        Assert.False(loaded.StoreThumbnails);
        Assert.True(loaded.FirstRunCompleted);
        Assert.Single(loaded.CustomTemplates);
        Assert.Equal("Мой шаблон", loaded.CustomTemplates[0].Title);
    }

    [Fact]
    public async Task LoadAsync_CorruptedFileFallsBackToDefaults()
    {
        var path = Path.Combine(_directory, "bad.json");
        await File.WriteAllTextAsync(path, "{ not valid json");
        var store = new JsonSettingsStore(path);

        var settings = await store.LoadAsync();

        Assert.Equal("deepseek-flash", settings.Model);
    }

    [Fact]
    public void AppSettings_DoesNotContainSecretProperties()
    {
        var suspicious = typeof(AppSettings).GetProperties()
            .Where(p => !p.Name.StartsWith("Hotkey", StringComparison.OrdinalIgnoreCase))
            .Where(p => p.Name.Contains("ApiKey", StringComparison.OrdinalIgnoreCase)
                        || p.Name.Contains("Secret", StringComparison.OrdinalIgnoreCase)
                        || p.Name.Contains("Password", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Assert.Empty(suspicious);
    }

    [Fact]
    public void Normalize_ClampsValuesAndKeepsDefaultsForInvalid()
    {
        var settings = new AppSettings
        {
            ContextMessages = 500,
            MaxSegmentSeconds = 500,
            SilenceTimeoutMs = 50000,
            VadThreshold = 0.9,
            WindowOpacity = 0.01,
            ChatFontSize = 4,
            HistoryRetentionDays = 42,
            BaseUrl = "   ",
            Model = "   ",
            SystemPrompt = " ",
            HotkeyScreenshot = "",
            HotkeyScrollUp = "",
            HotkeyScrollDown = "",
            CaptureMaxLongSide = 10,
        };

        settings.Normalize();

        Assert.Equal(50, settings.ContextMessages);
        Assert.Equal(110, settings.MaxSegmentSeconds);
        Assert.Equal(10000, settings.SilenceTimeoutMs);
        Assert.Equal(0.25, settings.VadThreshold);
        Assert.Equal(0.2, settings.WindowOpacity);
        Assert.Equal(9, settings.ChatFontSize);
        Assert.Equal(30, settings.HistoryRetentionDays);
        Assert.Equal("https://api.deepseek.com", settings.BaseUrl);
        Assert.Equal("deepseek-flash", settings.Model);
        Assert.Equal(AppSettings.DefaultSystemPrompt, settings.SystemPrompt);
        Assert.Equal("Ctrl+Shift+Alt+1", settings.HotkeyScreenshot);
        Assert.Equal("Ctrl+Alt+Up", settings.HotkeyScrollUp);
        Assert.Equal("Ctrl+Alt+Down", settings.HotkeyScrollDown);
        Assert.Equal(640, settings.CaptureMaxLongSide);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

public sealed class SqliteHistoryRepositoryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "scp-history-" + Guid.NewGuid().ToString("N"));
    private readonly string _dbPath;
    private readonly SqliteHistoryRepository _repository;

    public SqliteHistoryRepositoryTests()
    {
        Directory.CreateDirectory(_directory);
        _dbPath = Path.Combine(_directory, "history.db");
        _repository = new SqliteHistoryRepository(_dbPath, new DpapiDataProtector());
    }

    private static Dialog CreateDialog(string title, string secretText)
    {
        var dialog = new Dialog { Title = title };
        dialog.Messages.Add(new ChatMessage { DialogId = dialog.Id, Role = MessageRole.User, Text = secretText });
        dialog.Messages.Add(new ChatMessage { DialogId = dialog.Id, Role = MessageRole.Assistant, Text = "Ответ ассистента: " + secretText, Status = MessageStatus.Complete });
        dialog.Messages.Add(new ChatMessage
        {
            DialogId = dialog.Id,
            Role = MessageRole.Transcript,
            Text = "Распознанная речь: " + secretText,
            StartOffsetMs = 1500,
            DurationMs = 1200,
        });
        return dialog;
    }

    [Fact]
    public async Task RoundTrip_EncryptsTextsAndRestoresMessages()
    {
        await _repository.InitializeAsync();
        var dialog = CreateDialog("Заголовок-секрет", "СЕКРЕТНАЯ_ФРАЗА_12345");
        dialog.Messages[0].Attachment = new ScreenshotAttachment(new byte[] { 9, 8, 7 }, 640, 480, 12345);
        dialog.Messages[0].Status = MessageStatus.Complete;

        await _repository.UpsertDialogAsync(dialog);
        foreach (var message in dialog.Messages)
        {
            await _repository.AddMessageAsync(dialog.Id, message);
        }

        var assistant = dialog.Messages[1];
        assistant.Status = MessageStatus.Complete;
        assistant.Usage = new TokenUsage(100, 50, 5, 155);
        assistant.Model = "deepseek-flash";
        await _repository.UpdateMessageAsync(assistant);

        var summaries = await _repository.GetDialogsAsync();
        var summary = Assert.Single(summaries);
        Assert.Equal("Заголовок-секрет", summary.Title);
        Assert.Equal(3, summary.MessageCount);

        var loaded = await _repository.GetDialogAsync(dialog.Id);
        Assert.NotNull(loaded);
        Assert.Equal("Заголовок-секрет", loaded!.Title);
        Assert.Equal(3, loaded.Messages.Count);
        Assert.Equal("СЕКРЕТНАЯ_ФРАЗА_12345", loaded.Messages[0].Text);
        Assert.Equal(new byte[] { 9, 8, 7 }, loaded.Messages[0].Attachment!.ThumbnailPng);
        Assert.Equal(640, loaded.Messages[0].Attachment!.Width);
        Assert.Equal(155, loaded.Messages[1].Usage!.Total);
        Assert.Equal(5, loaded.Messages[1].Usage!.ReasoningTokens);
        Assert.Equal(1500, loaded.Messages[2].StartOffsetMs);
        Assert.Equal(MessageRole.Transcript, loaded.Messages[2].Role);

        // Закрываем pooled-соединения, чтобы файлы БД не были заняты при проверке их содержимого.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _dbPath, _dbPath + "-wal" }.Where(File.Exists))
        {
            var bytes = await File.ReadAllBytesAsync(file);
            Assert.False(Contains(bytes, System.Text.Encoding.UTF8.GetBytes("СЕКРЕТНАЯ_ФРАЗА_12345")));
            Assert.False(Contains(bytes, System.Text.Encoding.UTF8.GetBytes("Заголовок-секрет")));
        }
    }

    [Fact]
    public async Task PurgeOlderThan_DeletesOnlyOldDialogs()
    {
        await _repository.InitializeAsync();
        var oldDialog = CreateDialog("Старый", "old");
        oldDialog.UpdatedAt = DateTimeOffset.UtcNow.AddDays(-40);
        var newDialog = CreateDialog("Новый", "new");
        await _repository.UpsertDialogAsync(oldDialog);
        await _repository.UpsertDialogAsync(newDialog);

        var removed = await _repository.PurgeOlderThanAsync(DateTimeOffset.UtcNow.AddDays(-30));

        Assert.Equal(1, removed);
        var remaining = await _repository.GetDialogsAsync();
        Assert.Equal("Новый", Assert.Single(remaining).Title);
        Assert.Null(await _repository.GetDialogAsync(oldDialog.Id));
    }

    [Fact]
    public async Task DeleteAndClear_RemoveDialogsAndMessages()
    {
        await _repository.InitializeAsync();
        var first = CreateDialog("Первый", "one");
        var second = CreateDialog("Второй", "two");
        await _repository.UpsertDialogAsync(first);
        await _repository.AddMessageAsync(first.Id, first.Messages[0]);
        await _repository.UpsertDialogAsync(second);
        await _repository.AddMessageAsync(second.Id, second.Messages[0]);

        await _repository.DeleteDialogAsync(first.Id);
        Assert.Null(await _repository.GetDialogAsync(first.Id));
        Assert.Equal("Второй", Assert.Single(await _repository.GetDialogsAsync()).Title);

        await _repository.ClearAsync();
        Assert.Empty(await _repository.GetDialogsAsync());
    }

    private static bool Contains(byte[] haystack, byte[] needle)
    {
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
        {
            var found = true;
            for (var j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    found = false;
                    break;
                }
            }

            if (found)
            {
                return true;
            }
        }

        return false;
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
        catch (Exception)
        {
        }

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

public sealed class Pcm16kMonoConverterTests
{
    [Fact]
    public void ConvertsFloatStereo48kToPcm16Mono16k()
    {
        const int sourceRate = 48000;
        const int frames = 4800; // 0.1 с
        var buffer = new byte[frames * 2 * 4];
        var offset = 0;
        for (var i = 0; i < frames; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(offset), 0.5f);
            BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(offset + 4), 0.25f);
            offset += 8;
        }

        var converter = new Pcm16kMonoConverter(WaveFormat.CreateIeeeFloatWaveFormat(sourceRate, 2));
        var result = converter.Convert(buffer, buffer.Length);

        Assert.InRange(result.Length, 1599, 1601);
        Assert.All(result, sample => Assert.InRange(sample, (short)12270, (short)12310));
    }

    [Fact]
    public void PassesThroughPcm16Mono16k()
    {
        var samples = new short[] { 1000, -2000, 32767, -32768, 0 };
        var buffer = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(i * 2), samples[i]);
        }

        var converter = new Pcm16kMonoConverter(new WaveFormat(16000, 16, 1));
        var result = converter.Convert(buffer, buffer.Length);

        Assert.Equal(samples, result);
    }

    [Fact]
    public void UnsupportedFormat_Throws()
    {
        var format = new WaveFormat(8000, 8, 1);

        Assert.Throws<NotSupportedException>(() => new Pcm16kMonoConverter(format));
    }
}

public sealed class AiErrorFormatterTests
{
    [Fact]
    public void FormatsKnownErrorsInRussian()
    {
        Assert.Contains("Ключ API не указан", SystemControlPanel.Application.Ai.AiErrorFormatter.ToUserMessage(new AiApiException(AiErrorKind.MissingApiKey, "x")));
        Assert.Contains("Ключ API не принят", SystemControlPanel.Application.Ai.AiErrorFormatter.ToUserMessage(new AiApiException(AiErrorKind.Unauthorized, "x")));
        Assert.Contains("Недостаточно средств", SystemControlPanel.Application.Ai.AiErrorFormatter.ToUserMessage(new AiApiException(AiErrorKind.InsufficientBalance, "x")));
        Assert.Contains("Нет связи", SystemControlPanel.Application.Ai.AiErrorFormatter.ToUserMessage(new AiApiException(AiErrorKind.Network, "x")));
    }

    [Fact]
    public void InvalidRequest_IncludesProviderMessageButShortensIt()
    {
        var message = SystemControlPanel.Application.Ai.AiErrorFormatter.ToUserMessage(
            new AiApiException(AiErrorKind.InvalidRequest, new string('x', 500)));

        Assert.Contains("Запрос отклонён", message);
        Assert.True(message.Length < 240);
    }

    [Fact]
    public void Cancellation_IsReportedAsCancelled()
    {
        Assert.Equal("Запрос отменён.", SystemControlPanel.Application.Ai.AiErrorFormatter.ToUserMessage(new OperationCanceledException()));
    }
}
