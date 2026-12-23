using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using SystemControlPanel.Application.Abstractions;
using SystemControlPanel.Application.Audio;
using SystemControlPanel.Application.Settings;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Errors;
using SystemControlPanel.Domain.Models;
using SystemControlPanel.Domain.Settings;
using SystemControlPanel.Infrastructure.Capture;
using SystemControlPanel.ViewModels;

namespace SystemControlPanel.Tests;

public sealed class MainViewModelTests
{
    private sealed class FakeAiProvider : IAiProvider
    {
        public List<AiRequest> Requests { get; } = new();
        public int FailFirstCalls { get; set; }
        public string ReplyText { get; set; } = "Готовый ответ";

        public Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<string>>(new[] { "deepseek-flash" });
        }

        public async IAsyncEnumerable<AiStreamChunk> StreamAsync(AiRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var call = Requests.Count;
            await Task.Yield();
            if (call <= FailFirstCalls)
            {
                throw new AiApiException(AiErrorKind.ServerError, "temporary failure", 500);
            }

            var half = Math.Max(1, ReplyText.Length / 2);
            var parts = new[] { ReplyText[..half], ReplyText[half..] };
            foreach (var part in parts)
            {
                await Task.Yield();
                yield return new AiStreamChunk(ContentDelta: part);
            }

            yield return new AiStreamChunk(Usage: new TokenUsage(10, 5, 0, 15));
        }
    }

    private sealed class BlockingAiProvider : IAiProvider
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<AiRequest> Requests { get; } = new();
        public Task Started => _started.Task;
        public void Release() => _release.TrySetResult();

        public Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<string>>(new[] { "deepseek-flash" });
        }

        public async IAsyncEnumerable<AiStreamChunk> StreamAsync(
            AiRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            var call = Requests.Count;
            if (call == 1)
            {
                _started.TrySetResult();
                await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            await Task.Yield();
            yield return new AiStreamChunk(ContentDelta: $"Ответ {call}");
            yield return new AiStreamChunk(Usage: new TokenUsage(10, 5, 0, 15));
        }
    }

    private sealed class FakeHistoryRepository : IHistoryRepository
    {
        public List<Dialog> Dialogs { get; } = new();
        public int AddedMessages { get; private set; }
        public int UpdatedMessages { get; private set; }

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<DialogSummary>> GetDialogsAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<DialogSummary>>(Dialogs
                .Select(d => new DialogSummary(d.Id, d.Title, d.CreatedAt, d.UpdatedAt, d.Messages.Count))
                .ToList());
        }

        public Task<Dialog?> GetDialogAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Dialogs.FirstOrDefault(d => d.Id == id));
        }

        public Task UpsertDialogAsync(Dialog dialog, CancellationToken cancellationToken = default)
        {
            if (!Dialogs.Contains(dialog))
            {
                Dialogs.Add(dialog);
            }

            return Task.CompletedTask;
        }

        public Task AddMessageAsync(Guid dialogId, ChatMessage message, CancellationToken cancellationToken = default)
        {
            AddedMessages++;
            return Task.CompletedTask;
        }

        public Task UpdateMessageAsync(ChatMessage message, CancellationToken cancellationToken = default)
        {
            UpdatedMessages++;
            return Task.CompletedTask;
        }

        public Task DeleteDialogAsync(Guid dialogId, CancellationToken cancellationToken = default)
        {
            Dialogs.RemoveAll(d => d.Id == dialogId);
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            Dialogs.Clear();
            return Task.CompletedTask;
        }

        public Task<int> PurgeOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default)
        {
            var count = Dialogs.RemoveAll(d => d.UpdatedAt < cutoffUtc);
            return Task.FromResult(count);
        }
    }

    private sealed class FakeScreenCapture : IScreenCapture
    {
        public IReadOnlyList<MonitorInfo> GetMonitors()
        {
            return new[] { new MonitorInfo(0, "Монитор 1 (основной)", new ScreenRect(0, 0, 64, 48), true) };
        }

        public Task<RawScreenFrame> CaptureAsync(ScreenCaptureRequest request, CancellationToken cancellationToken = default)
        {
            const int width = 800;
            const int height = 600;
            var pixels = new byte[width * height * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 200;
                pixels[i + 1] = 100;
                pixels[i + 2] = 50;
                pixels[i + 3] = 255;
            }

            return Task.FromResult(new RawScreenFrame(pixels, width, height));
        }
    }

    private sealed class FakeAudioCaptureService : IAudioCaptureService
    {
        public bool IsCapturing { get; private set; }
        public event EventHandler<AudioSegmentEventArgs>? SegmentReady { add { } remove { } }
        public event EventHandler<AudioCaptureFaultedEventArgs>? Faulted { add { } remove { } }
        public IReadOnlyList<AudioDeviceInfo> GetOutputDevices() => Array.Empty<AudioDeviceInfo>();
        public IReadOnlyList<AudioDeviceInfo> GetInputDevices() => Array.Empty<AudioDeviceInfo>();
        public Task StartAsync(AudioCaptureOptions options, CancellationToken cancellationToken = default) { IsCapturing = true; return Task.CompletedTask; }
        public Task StopAsync() { IsCapturing = false; return Task.CompletedTask; }
        public ValueTask DisposeAsync() { IsCapturing = false; return ValueTask.CompletedTask; }
    }

    private sealed class FakeTranscriber : ITranscriber
    {
        public Task<TranscriptResult> TranscribeAsync(AudioSegment segment, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new TranscriptResult("распознанный текст", 1000, "req"));
        }
    }

    private sealed class FakeRegionSelector : IRegionSelector
    {
        public Task<ScreenRect?> SelectRegionAsync(CancellationToken cancellationToken = default) => Task.FromResult<ScreenRect?>(null);
    }

    private sealed class Environment
    {
        public FakeAiProvider Ai { get; } = new();
        public FakeHistoryRepository History { get; } = new();
        public InMemorySecretStore Secrets { get; }
        public RuntimeSettings Runtime { get; }
        public MainViewModel ViewModel { get; }

        public Environment(string? apiKey = "sk-test", IAiProvider? aiProvider = null)
        {
            Secrets = new InMemorySecretStore(apiKey);
            var settings = new AppSettings { ContextMessages = 10, ChatFontSize = 13, WindowOpacity = 1.0, Topmost = true };
            var runtime = new RuntimeSettings(settings);
            Runtime = runtime;
            var transcriber = new FakeTranscriber();
            var queue = new TranscriptionQueue(transcriber, 2);
            ViewModel = new MainViewModel(
                runtime,
                Secrets,
                aiProvider ?? Ai,
                new FakeScreenCapture(),
                new WpfImageEncoder(),
                new FakeAudioCaptureService(),
                History,
                new FakeRegionSelector(),
                queue,
                Dispatcher.CurrentDispatcher);
            ViewModel.Initialize();
        }
    }

    [Fact]
    public async Task SendAsync_StreamsAnswerSavesHistoryAndUpdatesState()
    {
        var env = new Environment();
        var vm = env.ViewModel;

        vm.InputText = "Привет, ассистент!";
        await vm.SendAsync();

        Assert.Equal(2, vm.Messages.Count);
        Assert.Equal(MessageRole.User, vm.Messages[0].Role);
        Assert.Equal("Привет, ассистент!", vm.Messages[0].Message.Text);
        var answer = vm.Messages[1];
        Assert.Equal(MessageRole.Assistant, answer.Role);
        Assert.Equal("Готовый ответ", answer.Message.Text);
        Assert.Equal(MessageStatus.Complete, answer.Message.Status);
        Assert.Equal(15, answer.Message.Usage!.Total);
        Assert.Equal(string.Empty, vm.InputText);
        Assert.False(vm.IsGenerating);
        Assert.Equal("Ожидание", vm.StatusText);
        Assert.Equal(2, env.History.AddedMessages);
        Assert.Equal(1, env.History.UpdatedMessages);
        var dialog = Assert.Single(env.History.Dialogs);
        Assert.Equal("Привет, ассистент!", dialog.Title);
        Assert.Equal(2, dialog.Messages.Count);

        var request = Assert.Single(env.Ai.Requests);
        Assert.Equal("deepseek-flash", request.Model);
        Assert.Equal("Привет, ассистент!", request.Messages[^1].Text);
        Assert.Null(request.Messages[^1].Image);
        Assert.Contains("Отвечай на языке вопроса", request.SystemPrompt);

        await vm.ShutdownAsync();
    }

    [Fact]
    public async Task SendAsync_WhenProviderFails_ShowsErrorAndAllowsRetryInSameBubble()
    {
        var env = new Environment();
        env.Ai.FailFirstCalls = 1;
        var vm = env.ViewModel;

        vm.InputText = "Повтори меня";
        await vm.SendAsync();

        Assert.Equal(2, vm.Messages.Count);
        var failed = vm.Messages[1];
        Assert.Equal(MessageStatus.Error, failed.Message.Status);
        Assert.Contains("временно недоступен", failed.ErrorMessage);
        Assert.True(vm.CanRetry);
        Assert.Equal("Ошибка", vm.StatusText);

        await vm.RetryAsync();

        Assert.Equal(2, vm.Messages.Count); // тот же пузырь ответа, без дублирования
        Assert.Equal(2, env.Ai.Requests.Count);
        Assert.Equal(MessageStatus.Complete, vm.Messages[1].Message.Status);
        Assert.Equal("Готовый ответ", vm.Messages[1].Message.Text);
        Assert.Equal(string.Empty, vm.Messages[1].ErrorMessage);
        Assert.False(vm.CanRetry);
        Assert.Equal("Ожидание", vm.StatusText);
        Assert.Equal(2, env.History.UpdatedMessages);

        await vm.ShutdownAsync();
    }

    [Fact]
    public async Task SendAsync_WithoutApiKey_AsksForSettingsAndKeepsInput()
    {
        var env = new Environment(apiKey: null);
        var vm = env.ViewModel;
        var settingsRequested = 0;
        vm.SettingsRequested += (_, _) => settingsRequested++;

        vm.InputText = "Вопрос без ключа";
        await vm.SendAsync();

        Assert.Equal(1, settingsRequested);
        Assert.Empty(env.Ai.Requests);
        Assert.Equal("Вопрос без ключа", vm.InputText);
        Assert.Single(vm.Messages);
        Assert.Equal(MessageRole.System, vm.Messages[0].Role);
        Assert.Contains("Ключ API не указан", vm.Messages[0].Message.Text);
        Assert.Equal("Ошибка", vm.StatusText);

        await vm.ShutdownAsync();
    }

    [Fact]
    public async Task CaptureThenSend_AttachesImageSendsDefaultPromptAndStoresOnlyThumbnail()
    {
        var env = new Environment();
        var vm = env.ViewModel;

        await vm.CaptureScreenshotAsync();

        Assert.True(vm.HasPendingAttachment);
        Assert.True(vm.CanSend);
        Assert.Contains("800×600", vm.PendingAttachmentLabel);

        await vm.SendAsync();

        Assert.False(vm.HasPendingAttachment);
        var request = Assert.Single(env.Ai.Requests);
        var last = request.Messages[^1];
        Assert.Equal("user", last.Role);
        Assert.NotNull(last.Image);
        Assert.Equal("image/png", last.Image!.MimeType);
        Assert.Equal("image/png", last.Image.MimeType);
        Assert.True(last.Image.Data.Length > 8);
        Assert.Contains("Проанализируй изображение", last.Text);

        Assert.Equal(2, vm.Messages.Count);
        var attachment = vm.Messages[0].Message.Attachment;
        Assert.NotNull(attachment);
        Assert.Equal(800, attachment!.Width);
        Assert.Equal(600, attachment.Height);
        Assert.NotNull(attachment.ThumbnailPng);
        Assert.NotEqual(last.Image.Data.Length, attachment.ThumbnailPng!.Length); // сохранена миниатюра, а не полный кадр
        Assert.NotNull(vm.Messages[0].Thumbnail);

        await vm.ShutdownAsync();
    }

    [Fact]
    public async Task WindowOpacityPercent_ClampsRangeAndPersistsInRuntimeSettings()
    {
        var env = new Environment();
        var vm = env.ViewModel;

        Assert.Equal(100, vm.WindowOpacityPercent);
        Assert.Equal(1.0, vm.WindowOpacity);

        vm.WindowOpacityPercent = 45;

        Assert.Equal(45, vm.WindowOpacityPercent);
        Assert.Equal(0.45, vm.WindowOpacity, 3);
        Assert.Equal("45 %", vm.WindowOpacityPercentText);
        Assert.Equal(0.45, env.Runtime.Current.WindowOpacity, 3);

        vm.WindowOpacityPercent = 5;
        Assert.Equal(20, vm.WindowOpacityPercent);
        Assert.Equal(0.2, vm.WindowOpacity, 3);

        vm.WindowOpacityPercent = 500;
        Assert.Equal(100, vm.WindowOpacityPercent);
        Assert.Equal(1.0, vm.WindowOpacity, 3);

        await vm.ShutdownAsync();
    }

    [Fact]
    public async Task CaptureAndSendScreenshotAsync_WithEmptyInput_CapturesAndSendsImmediately()
    {
        var env = new Environment();
        var vm = env.ViewModel;

        await vm.CaptureAndSendScreenshotAsync();

        var request = Assert.Single(env.Ai.Requests);
        var last = request.Messages[^1];
        Assert.Equal("user", last.Role);
        Assert.NotNull(last.Image);
        Assert.Equal("image/png", last.Image!.MimeType);
        Assert.Contains("Проанализируй изображение", last.Text);
        Assert.Equal(2, vm.Messages.Count);
        Assert.Equal(MessageRole.User, vm.Messages[0].Role);
        Assert.NotNull(vm.Messages[0].Message.Attachment);
        Assert.Equal(MessageRole.Assistant, vm.Messages[1].Role);
        Assert.Equal("Готовый ответ", vm.Messages[1].Message.Text);
        Assert.False(vm.HasPendingAttachment);
        Assert.False(vm.IsGenerating);
        Assert.Equal(2, env.History.AddedMessages); // сообщение пользователя с кадром + сообщение ассистента

        await vm.ShutdownAsync();
    }

    [Fact]
    public async Task CaptureAndSendScreenshotAsync_IncludesTypedQuestionAndClearsInput()
    {
        var env = new Environment();
        var vm = env.ViewModel;
        vm.InputText = "Что не так на этом графике?";

        await vm.CaptureAndSendScreenshotAsync();

        var request = Assert.Single(env.Ai.Requests);
        var last = request.Messages[^1];
        Assert.NotNull(last.Image);
        Assert.StartsWith("Что не так на этом графике?", last.Text);
        Assert.Equal(string.Empty, vm.InputText);
        Assert.Equal(2, vm.Messages.Count);

        await vm.ShutdownAsync();
    }

    [Fact]
    public async Task RecognizedSpeech_WithDefaultSettings_IsSentToAiAsBilingualQuery()
    {
        var env = new Environment();
        var vm = env.ViewModel;
        var transcript = "So, explain please what is the deadline по проекту?";
        var outcome = new TranscriptOutcome(
            0,
            new AudioSegment(new byte[] { 1, 2, 3 }, TimeSpan.Zero, TimeSpan.FromSeconds(1)),
            new TranscriptResult(transcript, 1000, "req-1"),
            null);
        var method = typeof(MainViewModel).GetMethod("HandleTranscriptOutcomeAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);

        await (Task)method!.Invoke(vm, new object[] { outcome })!;

        Assert.Equal(3, vm.Messages.Count);
        Assert.Equal(MessageRole.Transcript, vm.Messages[0].Role);
        Assert.Equal(transcript, vm.Messages[0].Message.Text);
        Assert.Equal(MessageRole.User, vm.Messages[1].Role);
        Assert.Equal(MessageRole.Assistant, vm.Messages[2].Role);
        Assert.Equal("Готовый ответ", vm.Messages[2].Message.Text);
        var request = Assert.Single(env.Ai.Requests);
        var promptText = request.Messages[^1].Text;
        Assert.Contains(transcript, promptText);
        Assert.Contains("на русском языке", promptText);
        Assert.Contains("на английском", promptText);
        Assert.Contains("на их смеси", promptText);

        await vm.ShutdownAsync();
    }

    [Fact]
    public async Task SelectTemplate_CombinesWithTypedQuestion()
    {
        var env = new Environment();
        var vm = env.ViewModel;
        var brief = vm.Templates.Single(t => t.Id == "brief");
        vm.SelectedTemplate = brief;
        vm.InputText = "Что такое HTTP?";

        await vm.SendAsync();

        var request = Assert.Single(env.Ai.Requests);
        Assert.StartsWith("Что такое HTTP?", request.Messages[^1].Text);
        Assert.Contains("краткую суть", request.Messages[^1].Text);

        await vm.ShutdownAsync();
    }

    [Fact]
    public async Task ContextStatus_ShowsActuallySentContextAndResetsOnClear()
    {
        var env = new Environment();
        var vm = env.ViewModel;

        vm.InputText = "Первый вопрос";
        await vm.SendAsync();

        Assert.Equal("Контекст для модели: 2 из 10 последних реплик", vm.ContextStatusText);
        Assert.Equal("Первый вопрос", Assert.Single(env.Ai.Requests[0].Messages).Text);

        vm.ClearContext();

        Assert.Equal("Контекст для модели: 0 из 10 последних реплик", vm.ContextStatusText);

        vm.InputText = "Второй вопрос";
        await vm.SendAsync();

        Assert.Equal("Контекст для модели: 2 из 10 последних реплик", vm.ContextStatusText);
        Assert.Equal("Второй вопрос", Assert.Single(env.Ai.Requests[1].Messages).Text);

        await vm.ShutdownAsync();
    }

    [Fact]
    public async Task AutoAnswer_QueuesEveryTranscriptRecognizedDuringGeneration()
    {
        var provider = new BlockingAiProvider();
        var env = new Environment(aiProvider: provider);
        var vm = env.ViewModel;
        var handler = typeof(MainViewModel).GetMethod("HandleTranscriptOutcomeAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(handler);

        vm.InputText = "Запусти длинный ответ";
        var sendTask = vm.SendAsync();
        await provider.Started.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.IsGenerating);

        foreach (var text in new[] { "Первая фраза", "Вторая фраза" })
        {
            var outcome = new TranscriptOutcome(
                0,
                new AudioSegment(new byte[] { 1, 2, 3 }, TimeSpan.Zero, TimeSpan.FromSeconds(1)),
                new TranscriptResult(text, 1000, "req"),
                null);
            await (Task)handler!.Invoke(vm, new object[] { outcome })!;
        }

        provider.Release();
        await sendTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(3, provider.Requests.Count);
        Assert.Contains("Первая фраза", provider.Requests[1].Messages[^1].Text);
        Assert.Contains("Вторая фраза", provider.Requests[2].Messages[^1].Text);
        Assert.Equal(2, vm.Messages.Count(m => m.Role == MessageRole.Transcript));
        Assert.Equal(3, vm.Messages.Count(m => m.Role == MessageRole.Assistant));
        Assert.Equal(8, vm.Messages.Count);

        await vm.ShutdownAsync();
    }
}
