using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemControlPanel.Application.Abstractions;
using SystemControlPanel.Application.Ai;
using SystemControlPanel.Application.Audio;
using SystemControlPanel.Application.Settings;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Errors;
using SystemControlPanel.Domain.Models;
using SystemControlPanel.Domain.Settings;
using SystemControlPanel.Domain.Templates;

namespace SystemControlPanel.ViewModels;

/// <summary>
/// Главная ViewModel: лента диалога, ввод вопроса, прикрепление скриншота, прослушивание звука
/// и потоковая генерация ответа. Вся оркестрация UI-состояний находится здесь.
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private static readonly Serilog.ILogger Log = Serilog.Log.ForContext<MainViewModel>();

    private static readonly Brush IdleBrush = CreateBrush("#B8C4D9");
    private static readonly Brush ActiveBrush = CreateBrush("#7BE3A1");
    private static readonly Brush ErrorBrush = CreateBrush("#FF9A8F");

    private readonly RuntimeSettings _runtime;
    private readonly ISecretStore _secretStore;
    private readonly IAiProvider _aiProvider;
    private readonly IScreenCapture _screenCapture;
    private readonly IImageEncoder _imageEncoder;
    private readonly IAudioCaptureService _audioCapture;
    private readonly IHistoryRepository _history;
    private readonly IRegionSelector _regionSelector;
    private readonly TranscriptionQueue _transcriptions;
    private readonly Dispatcher _dispatcher;
    private readonly PromptBuilder _promptBuilder = new();
    private readonly CancellationTokenSource _lifetimeCts = new();

    private Dialog _activeDialog = new();
    private CancellationTokenSource? _generationCts;
    private EncodedImage? _pendingEncoded;
    private BitmapImage? _pendingThumbnail;
    private ChatMessage? _lastUserForRetry;
    private AiImage? _lastImageForRetry;
    private readonly Queue<string> _pendingAutoTranscripts = new();
    private bool _drainingAutoTranscripts;
    private int _contextStartIndex;
    private int _pendingTranscriptions;
    private bool _acceptSegments;
    private bool _listeningRequested;
    private bool _hotkeyScreenshotInProgress;

    private string _inputText = string.Empty;
    private TemplateOption? _selectedTemplate;
    private bool _isGenerating;
    private bool _isCapturing;
    private bool _isListening;
    private bool _isRecognizing;
    private bool _hasApiKey;
    private bool _canRetry;
    private string? _lastError;
    private string _statusText = "Ожидание";
    private Brush _statusBrush = IdleBrush;
    private double _chatFontSize = 13.0;
    private double _windowOpacity = 1.0;
    private bool _topmost = true;

    public MainViewModel(
        RuntimeSettings runtime,
        ISecretStore secretStore,
        IAiProvider aiProvider,
        IScreenCapture screenCapture,
        IImageEncoder imageEncoder,
        IAudioCaptureService audioCapture,
        IHistoryRepository history,
        IRegionSelector regionSelector,
        TranscriptionQueue transcriptionQueue,
        Dispatcher dispatcher)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _secretStore = secretStore ?? throw new ArgumentNullException(nameof(secretStore));
        _aiProvider = aiProvider ?? throw new ArgumentNullException(nameof(aiProvider));
        _screenCapture = screenCapture ?? throw new ArgumentNullException(nameof(screenCapture));
        _imageEncoder = imageEncoder ?? throw new ArgumentNullException(nameof(imageEncoder));
        _audioCapture = audioCapture ?? throw new ArgumentNullException(nameof(audioCapture));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _regionSelector = regionSelector ?? throw new ArgumentNullException(nameof(regionSelector));
        _transcriptions = transcriptionQueue ?? throw new ArgumentNullException(nameof(transcriptionQueue));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        SendCommand = new AsyncRelayCommand(SendAsync, () => CanSend);
        CaptureScreenshotCommand = new AsyncRelayCommand(CaptureScreenshotAsync, () => !IsGenerating && !IsCapturing);
        ToggleListeningCommand = new AsyncRelayCommand(ToggleListeningAsync, () => !IsCapturing);
        StopCommand = new RelayCommand(CancelGeneration, () => IsGenerating);
        AnswerTranscriptCommand = new AsyncRelayCommand(AnswerTranscriptAsync, () => CanAnswerTranscript);
        RetryCommand = new AsyncRelayCommand(RetryAsync, () => CanRetry && !IsGenerating);
        NewDialogCommand = new AsyncRelayCommand(NewDialogAsync, () => !IsGenerating);
        ClearContextCommand = new RelayCommand(ClearContext, () => !IsGenerating);
        RemovePendingAttachmentCommand = new RelayCommand(RemovePendingAttachment, () => HasPendingAttachment);
        OpenSettingsCommand = new RelayCommand(() => SettingsRequested?.Invoke(this, EventArgs.Empty));
        OpenHistoryCommand = new RelayCommand(() => HistoryRequested?.Invoke(this, EventArgs.Empty));
        HideWindowCommand = new RelayCommand(() => HideRequested?.Invoke(this, EventArgs.Empty));
        ExitCommand = new RelayCommand(() => ExitRequested?.Invoke(this, EventArgs.Empty));
        CopyMessageCommand = new RelayCommand<ChatMessageViewModel>(CopyMessage);

        Messages.CollectionChanged += OnMessagesChanged;
    }

    // --- События для оболочки приложения -------------------------------------
    public event EventHandler? SettingsRequested;
    public event EventHandler? HistoryRequested;
    public event EventHandler? HideRequested;
    public event EventHandler? ExitRequested;

    /// <summary>Запрос прокрутить ленту вниз (подписывается MainWindow).</summary>
    public event EventHandler? ScrollToEndRequested;

    // --- Коллекции и команды ---------------------------------------------------
    public ObservableCollection<ChatMessageViewModel> Messages { get; } = new();

    public ObservableCollection<TemplateOption> Templates { get; } = new();

    public IAsyncRelayCommand SendCommand { get; }
    public IAsyncRelayCommand CaptureScreenshotCommand { get; }
    public IAsyncRelayCommand ToggleListeningCommand { get; }
    public IRelayCommand StopCommand { get; }
    public IAsyncRelayCommand AnswerTranscriptCommand { get; }
    public IAsyncRelayCommand RetryCommand { get; }
    public IAsyncRelayCommand NewDialogCommand { get; }
    public IRelayCommand ClearContextCommand { get; }
    public IRelayCommand RemovePendingAttachmentCommand { get; }
    public IRelayCommand OpenSettingsCommand { get; }
    public IRelayCommand OpenHistoryCommand { get; }
    public IRelayCommand HideWindowCommand { get; }
    public IRelayCommand ExitCommand { get; }
    public IRelayCommand<ChatMessageViewModel> CopyMessageCommand { get; }

    public Guid ActiveDialogId => _activeDialog.Id;

    // --- Свойства состояния ----------------------------------------------------
    public string InputText
    {
        get => _inputText;
        set
        {
            if (SetProperty(ref _inputText, value))
            {
                OnPropertyChanged(nameof(CanSend));
                SendCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public TemplateOption? SelectedTemplate
    {
        get => _selectedTemplate;
        set
        {
            if (SetProperty(ref _selectedTemplate, value))
            {
                OnPropertyChanged(nameof(CanSend));
                SendCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsGenerating => _isGenerating;
    public bool IsCapturing => _isCapturing;
    public bool IsListening => _isListening;
    public bool IsRecognizing => _isRecognizing;

    public Visibility SendVisibility => IsGenerating ? Visibility.Collapsed : Visibility.Visible;

    public Visibility StopVisibility => IsGenerating ? Visibility.Visible : Visibility.Collapsed;

    public string ListeningButtonText => IsListening ? "Стоп звук" : "Звук";

    public bool HasApiKey
    {
        get => _hasApiKey;
        private set
        {
            if (SetProperty(ref _hasApiKey, value))
            {
                OnPropertyChanged(nameof(ApiKeyBannerVisibility));
            }
        }
    }

    public Visibility ApiKeyBannerVisibility => HasApiKey ? Visibility.Collapsed : Visibility.Visible;

    public bool CanRetry => _canRetry;

    public bool HasMessages => Messages.Count > 0;

    public Visibility EmptyStateVisibility => Messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>Показывает, сколько последних реплик реально попадёт в следующий запрос модели.</summary>
    public string ContextStatusText
    {
        get
        {
            var limit = Math.Clamp(_runtime.Current.ContextMessages, 0, 50);
            if (limit == 0)
            {
                return "Контекст для модели выключен";
            }

            var count = PromptBuilder.SelectContextMessages(
                _activeDialog.Messages.Skip(_contextStartIndex),
                limit).Count;
            return $"Контекст для модели: {count} из {limit} последних реплик";
        }
    }

    public Brush StatusBrush
    {
        get => _statusBrush;
        private set => SetProperty(ref _statusBrush, value);
    }

    public double ChatFontSize
    {
        get => _chatFontSize;
        private set => SetProperty(ref _chatFontSize, value);
    }

    public double WindowOpacity
    {
        get => _windowOpacity;
        private set
        {
            if (SetProperty(ref _windowOpacity, value))
            {
                OnPropertyChanged(nameof(WindowOpacityPercent));
                OnPropertyChanged(nameof(WindowOpacityPercentText));
            }
        }
    }

    /// <summary>Непрозрачность окна в процентах (20–100). Меньше значение — сильнее видно содержимое под окном.</summary>
    public double WindowOpacityPercent
    {
        get => Math.Round(_windowOpacity * 100);
        set
        {
            var percent = Math.Clamp(Math.Round(value), 20, 100);
            var opacity = percent / 100.0;
            if (Math.Abs(opacity - _windowOpacity) < 0.0005)
            {
                return;
            }

            WindowOpacity = opacity;
            _runtime.Current.WindowOpacity = opacity;
        }
    }

    public string WindowOpacityPercentText => Math.Round(_windowOpacity * 100) + " %";

    public bool Topmost
    {
        get => _topmost;
        private set => SetProperty(ref _topmost, value);
    }

    public bool HasPendingAttachment => _pendingEncoded is not null;

    public BitmapImage? PendingThumbnail
    {
        get => _pendingThumbnail;
        private set => SetProperty(ref _pendingThumbnail, value);
    }

    public string PendingAttachmentLabel { get; private set; } = string.Empty;

    public bool CanSend => !IsGenerating
                           && (HasPendingAttachment
                               || !string.IsNullOrWhiteSpace(InputText)
                               || !string.IsNullOrWhiteSpace(SelectedTemplate?.Prompt));

    public bool CanAnswerTranscript
    {
        get
        {
            if (IsGenerating)
            {
                return false;
            }

            for (var i = Messages.Count - 1; i >= 0; i--)
            {
                if (Messages[i].Role == MessageRole.Transcript && !string.IsNullOrWhiteSpace(Messages[i].Message.Text))
                {
                    return true;
                }
            }

            return false;
        }
    }

    // --- Инициализация -----------------------------------------------------------
    public void Initialize()
    {
        _transcriptions.OutcomeReady += OnTranscriptOutcome;
        _audioCapture.SegmentReady += OnAudioSegmentReady;
        _audioCapture.Faulted += OnAudioCaptureFaulted;

        ChatFontSize = _runtime.Current.ChatFontSize;
        WindowOpacity = _runtime.Current.WindowOpacity;
        Topmost = _runtime.Current.Topmost;
        RefreshTemplates();
        RefreshApiKeyState();
        RefreshStatus();
        RaiseCommandStates();
    }

    /// <summary>Вызывается оболочкой после сохранения настроек.</summary>
    public void OnSettingsChanged()
    {
        ChatFontSize = _runtime.Current.ChatFontSize;
        WindowOpacity = _runtime.Current.WindowOpacity;
        Topmost = _runtime.Current.Topmost;
        RefreshTemplates();
        RefreshApiKeyState();
        if (!_runtime.Current.AutoAnswer)
        {
            _pendingAutoTranscripts.Clear();
        }

        OnPropertyChanged(nameof(ContextStatusText));
        RefreshStatus();
        RaiseCommandStates();
    }

    private void RefreshApiKeyState()
    {
        try
        {
            HasApiKey = !string.IsNullOrWhiteSpace(_secretStore.GetApiKey());
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Не удалось прочитать ключ API из хранилища");
            HasApiKey = false;
        }
    }

    private void RefreshTemplates()
    {
        var previousId = SelectedTemplate?.Id;
        Templates.Clear();
        Templates.Add(TemplateOption.None);
        foreach (var template in BuiltInTemplates.All)
        {
            Templates.Add(new TemplateOption { Id = template.Id, Title = template.Title, Prompt = template.Text, IsBuiltIn = true });
        }

        foreach (var template in _runtime.Current.CustomTemplates)
        {
            Templates.Add(new TemplateOption { Id = template.Id, Title = template.Title, Prompt = template.Text, IsBuiltIn = false });
        }

        SelectedTemplate = Templates.FirstOrDefault(t => t.Id == previousId) ?? Templates[0];
    }

    // --- Команды и публичные действия для горячих клавиш -----------------------
    public Task SendAsync()
    {
        return SendCoreAsync();
    }

    /// <summary>Кнопка «Скриншот»: только прикрепить кадр к вопросу, без отправки.</summary>
    public Task CaptureScreenshotAsync()
    {
        return CaptureScreenshotCoreAsync();
    }

    /// <summary>
    /// Горячая клавиша скриншота: захватить экран и сразу отправить кадр в модель.
    /// Если в поле ввода уже есть текст или выбран шаблон, они включаются в запрос;
    /// иначе отправляется вопрос по умолчанию для скриншота.
    /// </summary>
    public async Task CaptureAndSendScreenshotAsync()
    {
        if (_hotkeyScreenshotInProgress || IsCapturing || IsGenerating)
        {
            return;
        }

        _hotkeyScreenshotInProgress = true;
        try
        {
            var captured = await CaptureScreenshotCoreAsync().ConfigureAwait(true);
            if (captured)
            {
                await SendAsync().ConfigureAwait(true);
            }
        }
        finally
        {
            _hotkeyScreenshotInProgress = false;
        }
    }

    private async Task<bool> CaptureScreenshotCoreAsync()
    {
        if (IsCapturing || IsGenerating)
        {
            return false;
        }

        var settings = _runtime.Current;
        SetCapturing(true);
        ClearError();
        var captured = false;
        try
        {
            var request = new ScreenCaptureRequest(settings.CaptureMode, settings.SelectedMonitorIndex);
            if (settings.CaptureMode == CaptureMode.Region)
            {
                var rect = await _regionSelector.SelectRegionAsync(_lifetimeCts.Token);
                if (rect is null)
                {
                    return false;
                }

                request = request with { Region = rect };
            }

            var frame = await _screenCapture.CaptureAsync(request, _lifetimeCts.Token);
            var encoded = await Task.Run(() => _imageEncoder.Encode(frame, settings.CaptureMaxLongSide), _lifetimeCts.Token);
            if (encoded.PngBytes.Length > 32 * 1024 * 1024)
            {
                throw new InvalidOperationException("Кадр слишком большой для отправки. Уменьшите разрешение в настройках.");
            }

            var thumbnail = DecodePng(encoded.ThumbnailPngBytes);
            _pendingEncoded = encoded;
            PendingThumbnail = thumbnail;
            PendingAttachmentLabel = $"Кадр прикреплён · {encoded.Width}×{encoded.Height}";
            captured = true;
            OnPropertyChanged(nameof(HasPendingAttachment));
            OnPropertyChanged(nameof(PendingAttachmentLabel));
            RemovePendingAttachmentCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanSend));
            SendCommand.NotifyCanExecuteChanged();
            Log.Information("Screenshot captured: {Width}x{Height}, {Bytes} bytes", encoded.Width, encoded.Height, encoded.PngBytes.Length);
        }
        catch (OperationCanceledException)
        {
            // Пользователь отменил выделение области или приложение закрывается.
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Не удалось захватить экран");
            SetError("Не удалось захватить экран: " + ex.Message);
        }
        finally
        {
            SetCapturing(false);
        }

        return captured;
    }

    public async Task ToggleListeningAsync()
    {
        if (_listeningRequested || IsListening)
        {
            await StopListeningAsync();
            return;
        }

        if (!EnsureApiKeyAvailable())
        {
            return;
        }

        ClearError();
        var settings = _runtime.Current;
        var options = new AudioCaptureOptions(
            settings.AudioSource,
            settings.LoopbackDeviceId,
            settings.MicrophoneDeviceId,
            settings.MaxSegmentSeconds,
            settings.SilenceTimeoutMs,
            settings.VadThreshold);

        _listeningRequested = true;
        try
        {
            await _audioCapture.StartAsync(options, _lifetimeCts.Token);
            _acceptSegments = true;
            SetListening(true);
            Log.Information("Listening started: {Source}", settings.AudioSource);
        }
        catch (Exception ex)
        {
            _listeningRequested = false;
            _acceptSegments = false;
            SetListening(false);
            Log.Warning(ex, "Не удалось начать прослушивание");
            SetError("Не удалось начать прослушивание: " + ex.Message);
        }

        RaiseCommandStates();
    }

    private async Task StopListeningAsync()
    {
        _listeningRequested = false;
        try
        {
            await _audioCapture.StopAsync();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Ошибка остановки прослушивания");
        }
        finally
        {
            _acceptSegments = false;
            SetListening(false);
            RaiseCommandStates();
        }
    }

    public void CancelGeneration()
    {
        var cts = _generationCts;
        if (cts is null || cts.IsCancellationRequested)
        {
            return;
        }

        try
        {
            cts.Cancel();
            Log.Information("Генерация ответа отменена пользователем");
        }
        catch (ObjectDisposedException)
        {
            // Генерация уже завершилась.
        }
    }

    public Task AnswerTranscriptAsync()
    {
        var transcript = GetLastTranscriptText();
        return transcript is null ? Task.CompletedTask : AnswerTranscriptInternalAsync(transcript, isAuto: false);
    }

    public async Task RetryAsync()
    {
        if (IsGenerating || !_canRetry || _lastUserForRetry is null)
        {
            return;
        }

        if (!EnsureApiKeyAvailable())
        {
            return;
        }

        var user = _lastUserForRetry;
        var reuse = _activeDialog.Messages.LastOrDefault(m => m.Role == MessageRole.Assistant && m.Status != MessageStatus.Complete
                                                              && m.CreatedAt >= user.CreatedAt);
        SetCanRetry(false);
        ClearError();
        await GenerateAssistantReplyAsync(user.Text, _lastImageForRetry, user, reuse).ConfigureAwait(true);
    }

    public async Task NewDialogAsync()
    {
        if (IsGenerating)
        {
            return;
        }

        _activeDialog = new Dialog();
        _contextStartIndex = 0;
        Messages.Clear();
        ResetConversationState();
        AddWelcomeNoticeIfNeeded();
        RefreshStatus();
        await Task.CompletedTask;
    }

    public async Task<bool> OpenDialogAsync(Dialog dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        if (IsGenerating)
        {
            AddSystemNotice("Дождитесь завершения ответа или нажмите «Стоп», затем откройте диалог из истории.");
            return false;
        }

        foreach (var message in dialog.Messages)
        {
            if (message.Status == MessageStatus.Streaming)
            {
                message.Status = MessageStatus.Cancelled;
            }
        }

        _activeDialog = dialog;
        _contextStartIndex = 0;
        Messages.Clear();
        foreach (var message in dialog.Messages)
        {
            Messages.Add(new ChatMessageViewModel(message));
        }

        ResetConversationState();
        RefreshStatus();
        RaiseCommandStates();
        await Task.CompletedTask;
        return true;
    }

    /// <summary>Уведомляет ViewModel об удалении диалогов из истории.</summary>
    public async Task OnHistoryChangedAsync(IReadOnlyCollection<Guid> deletedIds)
    {
        if (deletedIds.Contains(_activeDialog.Id) && !IsGenerating)
        {
            await NewDialogAsync();
        }
    }

    public void ClearContext()
    {
        if (IsGenerating)
        {
            return;
        }

        _contextStartIndex = _activeDialog.Messages.Count;
        _pendingAutoTranscripts.Clear();
        SetCanRetry(false);
        AddSystemNotice("Контекст для модели очищен. Сообщения остались в ленте.");
        OnPropertyChanged(nameof(ContextStatusText));
        RefreshStatus();
    }

    private async Task SendCoreAsync()
    {
        if (IsGenerating)
        {
            return;
        }

        if (!EnsureApiKeyAvailable())
        {
            return;
        }

        var settings = _runtime.Current;
        var text = PromptBuilder.ComposeUserText(InputText, SelectedTemplate?.Prompt, HasPendingAttachment);
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var encoded = _pendingEncoded;
        var thumbnailBitmap = _pendingThumbnail;
        var image = encoded is null ? null : new AiImage(encoded.PngBytes, "image/png");
        byte[]? storedThumbnail = null;
        var width = 0;
        var height = 0;
        long size = 0;
        if (encoded is not null)
        {
            width = encoded.Width;
            height = encoded.Height;
            size = encoded.PngBytes.Length;
            storedThumbnail = settings.StoreThumbnails ? encoded.ThumbnailPngBytes : null;
        }

        InputText = string.Empty;
        ClearPendingAttachmentInternal();
        ClearError();

        await SendUserMessageAsync(text, image, thumbnailBitmap, storedThumbnail, width, height, size).ConfigureAwait(true);
    }

    private async Task SendUserMessageAsync(
        string text,
        AiImage? image,
        BitmapImage? displayThumbnail,
        byte[]? storedThumbnailPng,
        int width,
        int height,
        long sizeBytes)
    {
        if (IsGenerating || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (!EnsureApiKeyAvailable())
        {
            return;
        }

        ClearError();
        var userMessage = new ChatMessage
        {
            DialogId = _activeDialog.Id,
            Role = MessageRole.User,
            Text = text,
            Status = MessageStatus.Complete,
            Attachment = image is null ? null : new ScreenshotAttachment(storedThumbnailPng, width, height, sizeBytes),
        };

        if (_activeDialog.Messages.Count == 0)
        {
            _activeDialog.Title = PromptBuilder.MakeTitle(text);
        }

        var vm = AddMessage(userMessage, displayThumbnail);
        vm.Refresh();
        await PersistNewMessageAsync(userMessage).ConfigureAwait(true);
        await GenerateAssistantReplyAsync(text, image, userMessage).ConfigureAwait(true);
    }

    private async Task GenerateAssistantReplyAsync(string userText, AiImage? image, ChatMessage userMessage, ChatMessage? reuseAssistant = null)
    {
        if (IsGenerating)
        {
            return;
        }

        var settings = _runtime.Current;
        var previousMessages = _activeDialog.Messages
            .Skip(_contextStartIndex)
            .Where(m => !ReferenceEquals(m, userMessage))
            .Where(m => m.Role is MessageRole.User or MessageRole.Assistant)
            .ToList();
        var request = _promptBuilder.BuildRequest(settings, previousMessages, userText, image);

        var assistant = reuseAssistant ?? new ChatMessage
        {
            DialogId = _activeDialog.Id,
            Role = MessageRole.Assistant,
            Status = MessageStatus.Streaming,
            Model = request.Model,
            Text = string.Empty,
        };

        ChatMessageViewModel vm;
        if (reuseAssistant is null)
        {
            vm = AddMessage(assistant, null);
        }
        else
        {
            assistant.Status = MessageStatus.Streaming;
            assistant.Text = string.Empty;
            assistant.Error = null;
            assistant.Usage = null;
            assistant.Model = request.Model;
            vm = Messages.LastOrDefault(m => ReferenceEquals(m.Message, assistant)) ?? new ChatMessageViewModel(assistant);
            vm.Refresh();
        }

        _lastUserForRetry = userMessage;
        _lastImageForRetry = image;
        SetCanRetry(false);
        ClearError();
        SetGenerating(true);

        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        _generationCts = cts;

        var receivedContent = false;
        try
        {
            if (reuseAssistant is null)
            {
                await PersistNewMessageAsync(assistant).ConfigureAwait(true);
            }

            await foreach (var chunk in _aiProvider.StreamAsync(request, cts.Token).ConfigureAwait(true))
            {
                if (!string.IsNullOrEmpty(chunk.ContentDelta))
                {
                    receivedContent = true;
                    assistant.Text += chunk.ContentDelta;
                    vm.Refresh();
                    RequestScrollToEnd();
                }

                if (chunk.Usage is not null)
                {
                    assistant.Usage = chunk.Usage;
                }
            }

            if (assistant.Status == MessageStatus.Streaming)
            {
                assistant.Status = MessageStatus.Complete;
                if (!receivedContent && string.IsNullOrEmpty(assistant.Text))
                {
                    assistant.Text = "(Модель вернула пустой ответ.)";
                }
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            assistant.Status = MessageStatus.Cancelled;
            SetCanRetry(true);
            Log.Information("Генерация ответа отменена; получено символов: {Length}", assistant.Text.Length);
        }
        catch (Exception ex)
        {
            assistant.Status = MessageStatus.Error;
            assistant.Error = AiErrorFormatter.ToUserMessage(ex);
            SetCanRetry(true);
            _lastError = assistant.Error;
            if (ex is AiApiException api)
            {
                Log.Warning("Chat request failed: {Kind}, HTTP {Status}, requestId {RequestId}", api.Kind, api.StatusCode, api.RequestId);
            }
            else
            {
                Log.Warning(ex, "Chat request failed");
            }
        }
        finally
        {
            _generationCts = null;
            cts.Dispose();
            vm.Refresh();
            SetGenerating(false);
            RefreshStatus();
            RaiseCommandStates();
            try
            {
                await _history.UpdateMessageAsync(assistant, _lifetimeCts.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                // Приложение завершает работу.
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Не удалось обновить сообщение в истории");
            }
        }

        if (!_drainingAutoTranscripts)
        {
            await DrainPendingAutoTranscriptsAsync().ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Последовательно отвечает на фрагменты речи, пришедшие во время генерации, не теряя их.
    /// Вложенный вызов из <see cref="GenerateAssistantReplyAsync"/> не запускает второй цикл.
    /// </summary>
    private async Task DrainPendingAutoTranscriptsAsync()
    {
        if (_drainingAutoTranscripts)
        {
            return;
        }

        _drainingAutoTranscripts = true;
        try
        {
            while (_runtime.Current.AutoAnswer && _pendingAutoTranscripts.Count > 0 && !IsGenerating)
            {
                var transcript = _pendingAutoTranscripts.Dequeue();
                await AnswerTranscriptInternalAsync(transcript, isAuto: true).ConfigureAwait(true);
                if (!HasApiKey)
                {
                    _pendingAutoTranscripts.Clear();
                    break;
                }
            }
        }
        finally
        {
            _drainingAutoTranscripts = false;
        }
    }

    private async Task AnswerTranscriptInternalAsync(string transcript, bool isAuto)
    {
        if (IsGenerating)
        {
            if (isAuto)
            {
                _pendingAutoTranscripts.Enqueue(transcript);
            }

            return;
        }

        if (!EnsureApiKeyAvailable())
        {
            return;
        }

        var templatePrompt = SelectedTemplate?.Prompt ?? BuiltInTemplates.GetOrDefault(BuiltInTemplates.DefaultId).Text;
        var prompt = PromptBuilder.ComposeTranscriptPrompt(templatePrompt, transcript);
        ClearError();
        await SendUserMessageAsync(prompt, null, null, null, 0, 0, 0).ConfigureAwait(true);
    }

    private bool EnsureApiKeyAvailable()
    {
        RefreshApiKeyState();
        if (HasApiKey)
        {
            return true;
        }

        SetError("Ключ API не указан. Сохраните ключ DeepSeek в настройках.");
        SettingsRequested?.Invoke(this, EventArgs.Empty);
        return false;
    }

    private void RefreshRecognizing()
    {
        var value = Volatile.Read(ref _pendingTranscriptions) > 0;
        if (_isRecognizing == value)
        {
            return;
        }

        _isRecognizing = value;
        OnPropertyChanged(nameof(IsRecognizing));
        RefreshStatus();
    }

    // --- События захвата звука и распознавания --------------------------------
    private void OnAudioSegmentReady(object? sender, AudioSegmentEventArgs e)
    {
        if (!_acceptSegments)
        {
            return;
        }

        Interlocked.Increment(ref _pendingTranscriptions);
        _transcriptions.Enqueue(e.Segment);
        PostToUi(RefreshRecognizing);
    }

    private void OnAudioCaptureFaulted(object? sender, AudioCaptureFaultedEventArgs e)
    {
        PostToUi(() => _ = HandleAudioFaultSafeAsync(e.Error));
    }

    private async Task HandleAudioFaultSafeAsync(Exception error)
    {
        try
        {
            await HandleAudioFaultAsync(error).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Ошибка обработки сбоя аудиоустройства");
        }
    }

    private async Task HandleAudioFaultAsync(Exception error)
    {
        if (!_listeningRequested)
        {
            return;
        }

        _acceptSegments = false;
        SetListening(false);
        Log.Warning(error, "Аудиопоток прерван; запускается восстановление");
        AddSystemNotice("Запись звука прервана: " + error.Message + " Пытаюсь восстановить…");
        var current = _runtime.Current;
        var options = new AudioCaptureOptions(
            current.AudioSource,
            current.LoopbackDeviceId,
            current.MicrophoneDeviceId,
            current.MaxSegmentSeconds,
            current.SilenceTimeoutMs,
            current.VadThreshold);

        try
        {
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(2 * attempt), _lifetimeCts.Token).ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (!_listeningRequested)
                {
                    return;
                }

                try
                {
                    await _audioCapture.StartAsync(options, _lifetimeCts.Token).ConfigureAwait(true);
                    _acceptSegments = true;
                    SetListening(true);
                    ClearError();
                    AddSystemNotice($"Прослушивание восстановлено (попытка {attempt}).");
                    Log.Information("Audio capture recovered on attempt {Attempt}", attempt);
                    return;
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Попытка восстановления аудио {Attempt} из 3 не удалась", attempt);
                    if (attempt == 3)
                    {
                        _listeningRequested = false;
                        SetError("Не удалось восстановить запись звука. Проверьте аудиоустройство и включите прослушивание снова.");
                    }
                }
            }
        }
        finally
        {
            if (!_listeningRequested)
            {
                _acceptSegments = false;
                SetListening(false);
            }

            RaiseCommandStates();
        }
    }

    private void OnTranscriptOutcome(object? sender, TranscriptOutcomeEventArgs e)
    {
        Interlocked.Decrement(ref _pendingTranscriptions);
        PostToUi(() =>
        {
            RefreshRecognizing();
            _ = HandleTranscriptOutcomeSafeAsync(e.Outcome);
        });
    }

    private async Task HandleTranscriptOutcomeSafeAsync(TranscriptOutcome outcome)
    {
        try
        {
            await HandleTranscriptOutcomeAsync(outcome).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Ошибка обработки результата распознавания");
            SetError("Ошибка обработки результата распознавания: " + ex.Message);
        }
    }

    private async Task HandleTranscriptOutcomeAsync(TranscriptOutcome outcome)
    {
        if (outcome.Error is not null)
        {
            if (outcome.Error is OperationCanceledException)
            {
                return;
            }

            var message = outcome.Error is AiApiException api
                ? AiErrorFormatter.ToUserMessage(api)
                : "Не удалось распознать фрагмент речи: " + outcome.Error.Message;
            if (outcome.Error is AiApiException apiError)
            {
                Log.Warning("ASR request failed: {Kind}, HTTP {Status}, requestId {RequestId}", apiError.Kind, apiError.StatusCode, apiError.RequestId);
            }
            else
            {
                Log.Warning(outcome.Error, "ASR request failed");
            }

            SetError(message);
            return;
        }

        var text = outcome.Result?.Text.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        ClearError();
        var messageModel = new ChatMessage
        {
            DialogId = _activeDialog.Id,
            Role = MessageRole.Transcript,
            Text = text,
            Status = MessageStatus.Complete,
            StartOffsetMs = (long)outcome.Segment.StartOffset.TotalMilliseconds,
            DurationMs = outcome.Result?.DurationMs ?? (int)outcome.Segment.Duration.TotalMilliseconds,
        };

        if (_activeDialog.Messages.Count == 0)
        {
            _activeDialog.Title = PromptBuilder.MakeTitle(text);
        }

        AddMessage(messageModel, null);
        await PersistNewMessageAsync(messageModel).ConfigureAwait(true);
        RaiseCommandStates();

        if (_runtime.Current.AutoAnswer)
        {
            if (IsGenerating || _drainingAutoTranscripts)
            {
                _pendingAutoTranscripts.Enqueue(text);
            }
            else
            {
                await AnswerTranscriptInternalAsync(text, isAuto: true).ConfigureAwait(true);
            }
        }
    }

    // --- Вспомогательные методы -------------------------------------------------
    private ChatMessageViewModel AddMessage(ChatMessage message, BitmapImage? thumbnailOverride)
    {
        _activeDialog.Messages.Add(message);
        var vm = new ChatMessageViewModel(message, thumbnailOverride);
        Messages.Add(vm);
        RequestScrollToEnd();
        return vm;
    }

    private void AddSystemNotice(string text)
    {
        var message = new ChatMessage
        {
            DialogId = _activeDialog.Id,
            Role = MessageRole.System,
            Text = text,
            Status = MessageStatus.Complete,
        };
        Messages.Add(new ChatMessageViewModel(message));
        RequestScrollToEnd();
    }

    private void AddWelcomeNoticeIfNeeded()
    {
        if (!HasApiKey)
        {
            AddSystemNotice("Ключ API не указан. Откройте настройки и сохраните ключ DeepSeek, чтобы отправлять запросы.");
        }
    }

    private async Task PersistNewMessageAsync(ChatMessage message)
    {
        try
        {
            _activeDialog.UpdatedAt = DateTimeOffset.UtcNow;
            await _history.UpsertDialogAsync(_activeDialog, _lifetimeCts.Token).ConfigureAwait(true);
            await _history.AddMessageAsync(_activeDialog.Id, message, _lifetimeCts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Приложение завершает работу.
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Не удалось сохранить сообщение в историю");
            AddSystemNotice("Не удалось сохранить сообщение в локальную историю. Подробности в логе.");
        }
    }

    private void ResetConversationState()
    {
        _contextStartIndex = 0;
        _lastUserForRetry = null;
        _lastImageForRetry = null;
        _pendingAutoTranscripts.Clear();
        _lastError = null;
        SetCanRetry(false);
        ClearPendingAttachmentInternal();
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(ContextStatusText));
        RaiseCommandStates();
    }

    private void ClearPendingAttachmentInternal()
    {
        _pendingEncoded = null;
        PendingThumbnail = null;
        PendingAttachmentLabel = string.Empty;
        OnPropertyChanged(nameof(HasPendingAttachment));
        OnPropertyChanged(nameof(PendingAttachmentLabel));
        OnPropertyChanged(nameof(CanSend));
        RemovePendingAttachmentCommand.NotifyCanExecuteChanged();
        SendCommand.NotifyCanExecuteChanged();
    }

    private void RemovePendingAttachment()
    {
        ClearPendingAttachmentInternal();
    }

    private void CopyMessage(ChatMessageViewModel? message)
    {
        if (message is null || string.IsNullOrEmpty(message.Message.Text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(message.Message.Text);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Не удалось скопировать ответ в буфер обмена");
            AddSystemNotice("Не удалось скопировать текст в буфер обмена.");
        }
    }

    private string? GetLastTranscriptText()
    {
        for (var i = Messages.Count - 1; i >= 0; i--)
        {
            if (Messages[i].Role == MessageRole.Transcript && !string.IsNullOrWhiteSpace(Messages[i].Message.Text))
            {
                return Messages[i].Message.Text;
            }
        }

        return null;
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(HasMessages));
        OnPropertyChanged(nameof(EmptyStateVisibility));
        OnPropertyChanged(nameof(CanAnswerTranscript));
        OnPropertyChanged(nameof(ContextStatusText));
        AnswerTranscriptCommand.NotifyCanExecuteChanged();
    }

    private void SetGenerating(bool value)
    {
        if (_isGenerating == value)
        {
            return;
        }

        _isGenerating = value;
        OnPropertyChanged(nameof(IsGenerating));
        OnPropertyChanged(nameof(SendVisibility));
        OnPropertyChanged(nameof(StopVisibility));
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(CanAnswerTranscript));
        OnPropertyChanged(nameof(ContextStatusText));
        RefreshStatus();
        RaiseCommandStates();
    }

    private void SetCapturing(bool value)
    {
        if (_isCapturing == value)
        {
            return;
        }

        _isCapturing = value;
        OnPropertyChanged(nameof(IsCapturing));
        RefreshStatus();
        RaiseCommandStates();
    }

    private void SetListening(bool value)
    {
        if (_isListening == value)
        {
            return;
        }

        _isListening = value;
        OnPropertyChanged(nameof(IsListening));
        OnPropertyChanged(nameof(ListeningButtonText));
        RefreshStatus();
        RaiseCommandStates();
    }

    private void SetCanRetry(bool value)
    {
        if (_canRetry == value)
        {
            return;
        }

        _canRetry = value;
        OnPropertyChanged(nameof(CanRetry));
        RetryCommand.NotifyCanExecuteChanged();
    }

    private void SetError(string message, bool addNotice = true)
    {
        _lastError = message;
        if (addNotice)
        {
            AddSystemNotice(message);
        }

        RefreshStatus();
    }

    private void ClearError()
    {
        if (_lastError is null)
        {
            return;
        }

        _lastError = null;
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        if (_lastError is not null)
        {
            StatusText = "Ошибка";
            StatusBrush = ErrorBrush;
            return;
        }

        var parts = new List<string>();
        if (_isListening)
        {
            parts.Add("Прослушивание");
        }

        if (_isRecognizing)
        {
            parts.Add("Распознавание");
        }

        if (_isGenerating)
        {
            parts.Add("Генерация ответа");
        }

        if (_isCapturing)
        {
            parts.Add("Захват экрана");
        }

        if (parts.Count == 0)
        {
            StatusText = "Ожидание";
            StatusBrush = IdleBrush;
        }
        else
        {
            StatusText = string.Join(" · ", parts);
            StatusBrush = ActiveBrush;
        }
    }

    private void RaiseCommandStates()
    {
        SendCommand.NotifyCanExecuteChanged();
        CaptureScreenshotCommand.NotifyCanExecuteChanged();
        ToggleListeningCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        AnswerTranscriptCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
        NewDialogCommand.NotifyCanExecuteChanged();
        ClearContextCommand.NotifyCanExecuteChanged();
        RemovePendingAttachmentCommand.NotifyCanExecuteChanged();
    }

    private void RequestScrollToEnd()
    {
        ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
    }

    private void PostToUi(Action action)
    {
        try
        {
            _dispatcher.BeginInvoke(action);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Не удалось поставить действие в очередь UI-потока");
        }
    }

    /// <summary>Останавливает генерацию и фоновые операции перед выходом из приложения.</summary>
    public async Task ShutdownAsync()
    {
        _listeningRequested = false;
        _acceptSegments = false;
        CancelGeneration();
        _transcriptions.OutcomeReady -= OnTranscriptOutcome;
        _audioCapture.SegmentReady -= OnAudioSegmentReady;
        _audioCapture.Faulted -= OnAudioCaptureFaulted;

        try
        {
            await _audioCapture.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Ошибка остановки звука при выходе");
        }

        _lifetimeCts.Cancel();
        try
        {
            _transcriptions.Dispose();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Ошибка освобождения очереди распознавания");
        }
    }

    private static SolidColorBrush CreateBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static BitmapImage? DecodePng(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        try
        {
            using var stream = new System.IO.MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
