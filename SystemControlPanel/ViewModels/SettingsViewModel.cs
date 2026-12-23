using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SystemControlPanel.Application.Ai;
using SystemControlPanel.Application.Input;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Errors;
using SystemControlPanel.Domain.Models;
using SystemControlPanel.Domain.Settings;
using SystemControlPanel.Domain.Templates;
using SystemControlPanel.Infrastructure.Ai;
using SystemControlPanel.Infrastructure.Updates;

namespace SystemControlPanel.ViewModels;

/// <summary>Редактируемая копия шаблона запроса для вкладки «Шаблоны».</summary>
public sealed class TemplateItemViewModel : ObservableObject
{
    private string _title;
    private string _text;

    public TemplateItemViewModel(PromptTemplate template)
    {
        Id = template.Id;
        IsBuiltIn = template.IsBuiltIn;
        _title = template.Title;
        _text = template.Text;
    }

    public string Id { get; }
    public bool IsBuiltIn { get; }
    public string Origin => IsBuiltIn ? "встроенный" : "пользовательский";

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    public string Text
    {
        get => _text;
        set => SetProperty(ref _text, value);
    }
}

/// <summary>ViewModel окна настроек. Редактирует копию <see cref="AppSettings"/> и сохраняет ключ в Credential Manager.</summary>
public sealed class SettingsViewModel : ObservableObject
{
    private static readonly Brush OkBrush = CreateBrush("#6FD69B");
    private static readonly Brush ErrorBrush = CreateBrush("#F08A80");
    private static readonly Brush NeutralBrush = CreateBrush("#A9B5C6");

    private readonly ISecretStore _secrets;
    private readonly IAiProvider _aiProvider;
    private readonly DeepSeekEndpoint _endpoint;
    private readonly IUpdateService _updates;
    private readonly Version _currentVersion;

    private string _newApiKey = string.Empty;
    private string _validationMessage = string.Empty;
    private string _connectionStatus = string.Empty;
    private Brush _connectionStatusBrush = NeutralBrush;
    private string _keyStatusText = string.Empty;
    private bool _isChecking;
    private TemplateItemViewModel? _selectedTemplateItem;
    private string _templateTitle = string.Empty;
    private string _templateText = string.Empty;
    private string _templateMessage = string.Empty;
    private DeviceChoice? _selectedLoopbackDevice;
    private DeviceChoice? _selectedMicrophoneDevice;
    private AppReleaseInfo? _availableUpdate;
    private bool _isCheckingUpdates;
    private bool _isInstallingUpdate;
    private string _updateStatusText = "Проверка обновлений ещё не выполнялась.";
    private double _updateProgress;

    public SettingsViewModel(
        AppSettings draft,
        ISecretStore secrets,
        IAiProvider aiProvider,
        DeepSeekEndpoint endpoint,
        IAudioCaptureService audioCapture,
        IScreenCapture screenCapture,
        IUpdateService? updateService = null,
        Version? currentVersion = null)
    {
        Settings = draft ?? throw new ArgumentNullException(nameof(draft));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _aiProvider = aiProvider ?? throw new ArgumentNullException(nameof(aiProvider));
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        ArgumentNullException.ThrowIfNull(audioCapture);
        ArgumentNullException.ThrowIfNull(screenCapture);
        _currentVersion = currentVersion ?? typeof(SettingsViewModel).Assembly.GetName().Version ?? new Version(0, 0);
        _updates = updateService ?? new GitHubUpdateService(currentVersion: _currentVersion);

        CaptureModes =
        [
            new LabeledValue<CaptureMode>(CaptureMode.ActiveMonitor, "Активный монитор"),
            new LabeledValue<CaptureMode>(CaptureMode.PrimaryMonitor, "Основной монитор"),
            new LabeledValue<CaptureMode>(CaptureMode.SelectedMonitor, "Выбранный монитор"),
            new LabeledValue<CaptureMode>(CaptureMode.ActiveWindow, "Активное окно"),
            new LabeledValue<CaptureMode>(CaptureMode.Region, "Область (выделить мышью)"),
        ];

        AudioSources =
        [
            new LabeledValue<AudioSourceKind>(AudioSourceKind.SystemLoopback, "Системный звук"),
            new LabeledValue<AudioSourceKind>(AudioSourceKind.Microphone, "Микрофон"),
            new LabeledValue<AudioSourceKind>(AudioSourceKind.Both, "Системный звук + микрофон"),
        ];

        ResponseLanguages =
        [
            new LabeledValue<string>("auto", "Как в вопросе"),
            new LabeledValue<string>("ru", "Русский"),
            new LabeledValue<string>("en", "English"),
        ];

        RetentionOptions =
        [
            new LabeledValue<int>(30, "30 дней"),
            new LabeledValue<int>(7, "7 дней"),
            new LabeledValue<int>(1, "1 день"),
            new LabeledValue<int>(90, "90 дней"),
            new LabeledValue<int>(0, "Бессрочно"),
        ];

        var sizes = new List<int> { 1280, 1600, 1920, 2560, 3840 };
        if (!sizes.Contains(Settings.CaptureMaxLongSide))
        {
            sizes.Add(Settings.CaptureMaxLongSide);
        }

        CaptureSizes = sizes.OrderBy(x => x).Select(x => new LabeledValue<int>(x, x + " px")).ToList();

        AvailableModels = new ObservableCollection<string> { "deepseek-flash", "deepseek-v4-pro" };
        if (!string.IsNullOrWhiteSpace(Settings.Model) && !AvailableModels.Contains(Settings.Model))
        {
            AvailableModels.Add(Settings.Model);
        }

        MonitorChoices = new ObservableCollection<LabeledValue<int>>();
        try
        {
            var monitors = screenCapture.GetMonitors();
            foreach (var monitor in monitors)
            {
                MonitorChoices.Add(new LabeledValue<int>(monitor.Index, monitor.Name));
            }
        }
        catch (Exception)
        {
            // Список мониторов не критичен для сохранения настроек.
        }

        if (MonitorChoices.Count == 0)
        {
            MonitorChoices.Add(new LabeledValue<int>(0, "Основной монитор"));
        }

        if (!MonitorChoices.Any(m => m.Value == Settings.SelectedMonitorIndex))
        {
            Settings.SelectedMonitorIndex = MonitorChoices[0].Value;
        }

        LoopbackDevices = new ObservableCollection<DeviceChoice> { new(null, "По умолчанию (системное устройство)") };
        MicrophoneDevices = new ObservableCollection<DeviceChoice> { new(null, "По умолчанию (системное устройство)") };
        try
        {
            foreach (var device in audioCapture.GetOutputDevices())
            {
                LoopbackDevices.Add(new DeviceChoice(device.Id, device.Name + (device.IsDefault ? "  (по умолчанию)" : string.Empty)));
            }

            foreach (var device in audioCapture.GetInputDevices())
            {
                MicrophoneDevices.Add(new DeviceChoice(device.Id, device.Name + (device.IsDefault ? "  (по умолчанию)" : string.Empty)));
            }
        }
        catch (Exception)
        {
            // Устройства могут отсутствовать; остаётся пункт «По умолчанию».
        }

        _selectedLoopbackDevice = LoopbackDevices.FirstOrDefault(d => d.Id == Settings.LoopbackDeviceId) ?? LoopbackDevices[0];
        _selectedMicrophoneDevice = MicrophoneDevices.FirstOrDefault(d => d.Id == Settings.MicrophoneDeviceId) ?? MicrophoneDevices[0];

        Templates = new ObservableCollection<TemplateItemViewModel>();
        foreach (var template in BuiltInTemplates.All)
        {
            Templates.Add(new TemplateItemViewModel(template));
        }

        foreach (var template in Settings.CustomTemplates)
        {
            Templates.Add(new TemplateItemViewModel(template with { IsBuiltIn = false }));
        }

        _selectedTemplateItem = Templates.FirstOrDefault();
        LoadTemplateFields();

        RefreshKeyStatus();

        CheckConnectionCommand = new AsyncRelayCommand(CheckConnectionAsync, () => !IsChecking);
        CheckUpdatesCommand = new AsyncRelayCommand(CheckForUpdatesAsync, () => CanCheckForUpdates);
        InstallUpdateCommand = new AsyncRelayCommand(InstallUpdateAsync, () => CanInstallUpdate);
        SaveCommand = new RelayCommand(Save);
        DeleteKeyCommand = new RelayCommand(DeleteKey);
        AddTemplateCommand = new RelayCommand(AddTemplate);
        SaveTemplateCommand = new RelayCommand(SaveTemplate, () => IsTemplateEditable);
        DeleteTemplateCommand = new RelayCommand(DeleteTemplate, () => IsTemplateEditable);
    }

    public AppSettings Settings { get; }

    /// <summary>Выбранная модель для нередактируемого ComboBox в окне настроек.</summary>
    public string SelectedModel
    {
        get => Settings.Model;
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && !string.Equals(Settings.Model, value, StringComparison.Ordinal))
            {
                Settings.Model = value;
                OnPropertyChanged();
            }
        }
    }

    public IReadOnlyList<LabeledValue<CaptureMode>> CaptureModes { get; }
    public IReadOnlyList<LabeledValue<AudioSourceKind>> AudioSources { get; }
    public IReadOnlyList<LabeledValue<string>> ResponseLanguages { get; }
    public IReadOnlyList<LabeledValue<int>> RetentionOptions { get; }
    public IReadOnlyList<LabeledValue<int>> CaptureSizes { get; }
    public ObservableCollection<LabeledValue<int>> MonitorChoices { get; }
    public ObservableCollection<string> AvailableModels { get; }
    public ObservableCollection<DeviceChoice> LoopbackDevices { get; }
    public ObservableCollection<DeviceChoice> MicrophoneDevices { get; }
    public ObservableCollection<TemplateItemViewModel> Templates { get; }

    public IAsyncRelayCommand CheckConnectionCommand { get; }
    public IAsyncRelayCommand CheckUpdatesCommand { get; }
    public IAsyncRelayCommand InstallUpdateCommand { get; }
    public IRelayCommand SaveCommand { get; }
    public IRelayCommand DeleteKeyCommand { get; }
    public IRelayCommand AddTemplateCommand { get; }
    public IRelayCommand SaveTemplateCommand { get; }
    public IRelayCommand DeleteTemplateCommand { get; }

    public event EventHandler? Saved;
    public event EventHandler? UpdateReadyToRestart;

    // --- Обновления ------------------------------------------------------------
    public string AppVersionText =>
        $"Версия {GitHubUpdateService.FormatVersion(_currentVersion)} · C# / .NET 10 / WPF · DeepSeek API (чат, vision, ASR) · Windows 11 x64";

    public string UpdateStatusText
    {
        get => _updateStatusText;
        private set => SetProperty(ref _updateStatusText, value);
    }

    public double UpdateProgress
    {
        get => _updateProgress;
        private set => SetProperty(ref _updateProgress, Math.Clamp(value, 0, 100));
    }

    public Visibility UpdateProgressVisibility => _isInstallingUpdate ? Visibility.Visible : Visibility.Collapsed;

    public string UpdateButtonText => _availableUpdate is null ? "Обновить" : $"Обновить до {_availableUpdate.TagName}";

    public bool IsCheckingUpdates
    {
        get => _isCheckingUpdates;
        private set
        {
            if (SetProperty(ref _isCheckingUpdates, value))
            {
                RefreshUpdateCommandStates();
            }
        }
    }

    public bool IsInstallingUpdate
    {
        get => _isInstallingUpdate;
        private set
        {
            if (SetProperty(ref _isInstallingUpdate, value))
            {
                OnPropertyChanged(nameof(UpdateProgressVisibility));
                RefreshUpdateCommandStates();
            }
        }
    }

    private bool CanCheckForUpdates => !_isCheckingUpdates && !_isInstallingUpdate;

    private bool CanInstallUpdate =>
        _availableUpdate is not null && !_isCheckingUpdates && !_isInstallingUpdate;

    // --- Ключ API --------------------------------------------------------------
    public string NewApiKey
    {
        get => _newApiKey;
        set => SetProperty(ref _newApiKey, value);
    }

    public string KeyStatusText
    {
        get => _keyStatusText;
        private set => SetProperty(ref _keyStatusText, value);
    }

    // --- Проверка подключения --------------------------------------------------
    public bool IsChecking
    {
        get => _isChecking;
        private set
        {
            if (SetProperty(ref _isChecking, value))
            {
                CheckConnectionCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string ConnectionStatus
    {
        get => _connectionStatus;
        private set
        {
            if (SetProperty(ref _connectionStatus, value))
            {
                OnPropertyChanged(nameof(ConnectionStatusVisibility));
            }
        }
    }

    public Visibility ConnectionStatusVisibility => string.IsNullOrWhiteSpace(ConnectionStatus) ? Visibility.Collapsed : Visibility.Visible;

    public Brush ConnectionStatusBrush
    {
        get => _connectionStatusBrush;
        private set => SetProperty(ref _connectionStatusBrush, value);
    }

    // --- Сообщение валидации ---------------------------------------------------
    public string ValidationMessage
    {
        get => _validationMessage;
        private set
        {
            if (SetProperty(ref _validationMessage, value))
            {
                OnPropertyChanged(nameof(ValidationVisibility));
            }
        }
    }

    public Visibility ValidationVisibility => string.IsNullOrWhiteSpace(ValidationMessage) ? Visibility.Collapsed : Visibility.Visible;

    // --- Устройства ------------------------------------------------------------
    public DeviceChoice? SelectedLoopbackDevice
    {
        get => _selectedLoopbackDevice;
        set => SetProperty(ref _selectedLoopbackDevice, value);
    }

    public DeviceChoice? SelectedMicrophoneDevice
    {
        get => _selectedMicrophoneDevice;
        set => SetProperty(ref _selectedMicrophoneDevice, value);
    }

    // --- Обёртки числовых настроек для слайдеров ------------------------------
    public double ContextMessagesValue
    {
        get => Settings.ContextMessages;
        set
        {
            var rounded = (int)Math.Round(value);
            if (Settings.ContextMessages != rounded)
            {
                Settings.ContextMessages = rounded;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ContextMessagesText));
            }
        }
    }

    public string ContextMessagesText => Settings.ContextMessages.ToString(CultureInfo.InvariantCulture) + " репл.";

    public double MaxSegmentSecondsValue
    {
        get => Settings.MaxSegmentSeconds;
        set
        {
            var rounded = (int)Math.Round(value);
            if (Settings.MaxSegmentSeconds != rounded)
            {
                Settings.MaxSegmentSeconds = rounded;
                OnPropertyChanged();
                OnPropertyChanged(nameof(MaxSegmentSecondsText));
            }
        }
    }

    public string MaxSegmentSecondsText => Settings.MaxSegmentSeconds + " с";

    public double SilenceTimeoutSecondsValue
    {
        get => Math.Round(Settings.SilenceTimeoutMs / 1000.0, 2);
        set
        {
            var milliseconds = (int)Math.Round(Math.Clamp(value, 0.25, 10.0) * 1000);
            if (Settings.SilenceTimeoutMs != milliseconds)
            {
                Settings.SilenceTimeoutMs = milliseconds;
                OnPropertyChanged();
                OnPropertyChanged(nameof(SilenceTimeoutSecondsText));
            }
        }
    }

    public string SilenceTimeoutSecondsText => (Settings.SilenceTimeoutMs / 1000.0).ToString("0.##", CultureInfo.InvariantCulture) + " с";

    public double VadThresholdValue
    {
        get => Settings.VadThreshold;
        set
        {
            var rounded = Math.Round(value, 3);
            if (Math.Abs(Settings.VadThreshold - rounded) > 0.0001)
            {
                Settings.VadThreshold = rounded;
                OnPropertyChanged();
                OnPropertyChanged(nameof(VadThresholdText));
            }
        }
    }

    public string VadThresholdText => Settings.VadThreshold.ToString("0.000", CultureInfo.InvariantCulture);

    public double WindowOpacityValue
    {
        get => Settings.WindowOpacity;
        set
        {
            var rounded = Math.Round(value, 2);
            if (Math.Abs(Settings.WindowOpacity - rounded) > 0.001)
            {
                Settings.WindowOpacity = rounded;
                OnPropertyChanged();
                OnPropertyChanged(nameof(WindowOpacityText));
            }
        }
    }

    public string WindowOpacityText => Math.Round(Settings.WindowOpacity * 100) + " %";

    public double ChatFontSizeValue
    {
        get => Settings.ChatFontSize;
        set
        {
            var rounded = Math.Round(value * 2) / 2;
            if (Math.Abs(Settings.ChatFontSize - rounded) > 0.01)
            {
                Settings.ChatFontSize = rounded;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ChatFontSizeText));
            }
        }
    }

    public string ChatFontSizeText => Settings.ChatFontSize.ToString("0.#", CultureInfo.InvariantCulture) + " pt";

    // --- Шаблоны ---------------------------------------------------------------
    public TemplateItemViewModel? SelectedTemplateItem
    {
        get => _selectedTemplateItem;
        set
        {
            if (SetProperty(ref _selectedTemplateItem, value))
            {
                LoadTemplateFields();
                OnPropertyChanged(nameof(IsTemplateEditable));
                OnPropertyChanged(nameof(TemplateOriginText));
                SaveTemplateCommand.NotifyCanExecuteChanged();
                DeleteTemplateCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsTemplateEditable => SelectedTemplateItem is { IsBuiltIn: false };

    public string TemplateOriginText => SelectedTemplateItem is null
        ? string.Empty
        : SelectedTemplateItem.IsBuiltIn ? "Встроенный шаблон — только для чтения" : "Пользовательский шаблон";

    public string TemplateTitle
    {
        get => _templateTitle;
        set => SetProperty(ref _templateTitle, value);
    }

    public string TemplateText
    {
        get => _templateText;
        set => SetProperty(ref _templateText, value);
    }

    public string TemplateMessage
    {
        get => _templateMessage;
        private set
        {
            if (SetProperty(ref _templateMessage, value))
            {
                OnPropertyChanged(nameof(TemplateMessageVisibility));
            }
        }
    }

    public Visibility TemplateMessageVisibility => string.IsNullOrWhiteSpace(TemplateMessage) ? Visibility.Collapsed : Visibility.Visible;

    // --- Действия --------------------------------------------------------------
    private void RefreshKeyStatus()
    {
        try
        {
            var hasKey = !string.IsNullOrWhiteSpace(_secrets.GetApiKey());
            KeyStatusText = hasKey
                ? "Ключ сохранён в Windows Credential Manager."
                : "Ключ не задан. Введите ключ DeepSeek и нажмите «Сохранить» или «Проверить подключение».";
        }
        catch (Exception ex)
        {
            KeyStatusText = "Не удалось прочитать ключ из Windows Credential Manager: " + ex.Message;
        }
    }

    private bool ApplyKeyFromInput()
    {
        if (string.IsNullOrWhiteSpace(NewApiKey))
        {
            RefreshKeyStatus();
            return !string.IsNullOrWhiteSpace(_secrets.GetApiKey());
        }

        try
        {
            _secrets.SetApiKey(NewApiKey.Trim());
            NewApiKey = string.Empty;
            RefreshKeyStatus();
            return true;
        }
        catch (Exception ex)
        {
            ValidationMessage = "Не удалось сохранить ключ API: " + ex.Message;
            return false;
        }
    }

    private void DeleteKey()
    {
        try
        {
            _secrets.DeleteApiKey();
            NewApiKey = string.Empty;
            ConnectionStatus = string.Empty;
            RefreshKeyStatus();
        }
        catch (Exception ex)
        {
            ValidationMessage = "Не удалось удалить ключ API: " + ex.Message;
        }
    }

    public async Task CheckForUpdatesAsync()
    {
        if (!CanCheckForUpdates)
        {
            return;
        }

        IsCheckingUpdates = true;
        _availableUpdate = null;
        UpdateStatusText = "Проверяю наличие обновлений…";
        try
        {
            var release = await _updates.CheckForUpdateAsync().ConfigureAwait(true);
            if (release is null)
            {
                UpdateStatusText = $"Установлена последняя версия ({GitHubUpdateService.FormatVersion(_currentVersion)}).";
            }
            else
            {
                _availableUpdate = release;
                UpdateStatusText =
                    $"Доступно обновление {release.TagName}. Текущая версия: {GitHubUpdateService.FormatVersion(_currentVersion)}.";
            }
        }
        catch (OperationCanceledException)
        {
            UpdateStatusText = "Не удалось проверить обновления: GitHub не ответил вовремя.";
        }
        catch (Exception ex)
        {
            UpdateStatusText = "Не удалось проверить обновления: " + ToUpdateErrorText(ex);
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    private async Task InstallUpdateAsync()
    {
        var release = _availableUpdate;
        if (release is null || !CanInstallUpdate)
        {
            return;
        }

        IsInstallingUpdate = true;
        UpdateProgress = 0;
        UpdateStatusText = $"Скачиваю {release.TagName}…";
        try
        {
            var progress = new Progress<double>(value => UpdateProgress = value);
            var downloadedExe = await _updates.DownloadUpdateAsync(release, progress).ConfigureAwait(true);
            UpdateProgress = 100;
            UpdateStatusText = "Обновление загружено и проверено. Перезапускаю приложение…";
            _updates.BeginInstall(downloadedExe);
            UpdateReadyToRestart?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException)
        {
            UpdateStatusText = "Не удалось скачать обновление: загрузка превысила допустимое время.";
            IsInstallingUpdate = false;
        }
        catch (Exception ex)
        {
            UpdateStatusText = "Не удалось установить обновление: " + ToUpdateErrorText(ex);
            IsInstallingUpdate = false;
        }
    }

    private void RefreshUpdateCommandStates()
    {
        CheckUpdatesCommand.NotifyCanExecuteChanged();
        InstallUpdateCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(UpdateButtonText));
    }

    private static string ToUpdateErrorText(Exception exception)
    {
        return exception switch
        {
            HttpRequestException => "нет связи с GitHub или запрос отклонён.",
            InvalidDataException => exception.Message,
            JsonException => "GitHub вернул неожиданный ответ.",
            IOException => "ошибка файловой системы: " + exception.Message,
            UnauthorizedAccessException => "нет прав на запись в папку обновления или приложения.",
            _ => exception.Message,
        };
    }

    private async Task CheckConnectionAsync()
    {
        ValidationMessage = string.Empty;
        if (!ValidateCommon(requireApiKey: true))
        {
            return;
        }

        if (!ApplyKeyFromInput())
        {
            return;
        }

        IsChecking = true;
        ConnectionStatus = "Проверка подключения…";
        ConnectionStatusBrush = NeutralBrush;
        try
        {
            _endpoint.BaseUrl = Settings.BaseUrl.Trim();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var models = await _aiProvider.GetModelsAsync(cts.Token).ConfigureAwait(true);
            if (models.Count > 0)
            {
                AvailableModels.Clear();
                foreach (var model in models)
                {
                    AvailableModels.Add(model);
                }

                if (!models.Contains(Settings.Model))
                {
                    Settings.Model = models.Contains("deepseek-flash") ? "deepseek-flash" : models[0];
                }

                OnPropertyChanged(nameof(SelectedModel));
                ConnectionStatus = "Подключение успешно. Доступные модели: " + string.Join(", ", models);
            }
            else
            {
                ConnectionStatus = "Подключение успешно, но сервис не вернул список моделей. Проверьте название модели вручную.";
            }

            ConnectionStatusBrush = OkBrush;
        }
        catch (OperationCanceledException)
        {
            ConnectionStatus = "Сервис не ответил вовремя. Проверьте адрес API и подключение к интернету.";
            ConnectionStatusBrush = ErrorBrush;
        }
        catch (Exception ex)
        {
            ConnectionStatus = AiErrorFormatter.ToUserMessage(ex);
            ConnectionStatusBrush = ErrorBrush;
        }
        finally
        {
            IsChecking = false;
        }
    }

    private void Save()
    {
        ValidationMessage = string.Empty;
        CommitTemplateEdits();
        if (!ValidateCommon(requireApiKey: false))
        {
            return;
        }

        if (!ApplyKeyFromInput())
        {
            return;
        }

        Settings.LoopbackDeviceId = SelectedLoopbackDevice?.Id;
        Settings.MicrophoneDeviceId = SelectedMicrophoneDevice?.Id;
        Settings.CustomTemplates = Templates
            .Where(t => !t.IsBuiltIn)
            .Select(t => new PromptTemplate(t.Id, string.IsNullOrWhiteSpace(t.Title) ? "Без названия" : t.Title.Trim(), t.Text.Trim(), false))
            .Where(t => t.Text.Length > 0)
            .ToList();
        Settings.Normalize();

        try
        {
            _endpoint.BaseUrl = Settings.BaseUrl;
        }
        catch (ArgumentException ex)
        {
            ValidationMessage = ex.Message;
            return;
        }

        Saved?.Invoke(this, EventArgs.Empty);
    }

    private bool ValidateCommon(bool requireApiKey)
    {
        if (!DeepSeekEndpoint.TryValidate(Settings.BaseUrl, out var normalizedUrl, out var urlError))
        {
            ValidationMessage = urlError;
            return false;
        }

        Settings.BaseUrl = normalizedUrl;
        if (string.IsNullOrWhiteSpace(Settings.Model))
        {
            ValidationMessage = "Укажите модель, например deepseek-flash.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(Settings.SystemPrompt))
        {
            ValidationMessage = "Системный промпт не может быть пустым.";
            return false;
        }

        if (!HotkeyInput.IsValid(Settings.HotkeyScreenshot, out var screenshot, out var hotkeyError))
        {
            ValidationMessage = "Снимок экрана: " + hotkeyError;
            return false;
        }

        if (!HotkeyInput.IsValid(Settings.HotkeyToggleListening, out var listening, out hotkeyError))
        {
            ValidationMessage = "Прослушивание: " + hotkeyError;
            return false;
        }

        if (!HotkeyInput.IsValid(Settings.HotkeyTogglePanel, out var panel, out hotkeyError))
        {
            ValidationMessage = "Показать/скрыть панель: " + hotkeyError;
            return false;
        }

        if (!HotkeyInput.IsValid(Settings.HotkeyToggleMouse, out var toggleMouse, out hotkeyError))
        {
            ValidationMessage = "Вкл./выкл. мышь: " + hotkeyError;
            return false;
        }

        if (!HotkeyInput.IsValid(Settings.HotkeyScrollUp, out var scrollUp, out hotkeyError))
        {
            ValidationMessage = "Прокрутка чата вверх: " + hotkeyError;
            return false;
        }

        if (!HotkeyInput.IsValid(Settings.HotkeyScrollDown, out var scrollDown, out hotkeyError))
        {
            ValidationMessage = "Прокрутка чата вниз: " + hotkeyError;
            return false;
        }

        var hotkeys = new[] { screenshot, listening, panel, toggleMouse, scrollUp, scrollDown };
        if (hotkeys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != hotkeys.Length)
        {
            ValidationMessage = "Горячие клавиши не должны совпадать. Назначьте разные сочетания.";
            return false;
        }

        Settings.HotkeyScreenshot = screenshot;
        Settings.HotkeyToggleListening = listening;
        Settings.HotkeyTogglePanel = panel;
        Settings.HotkeyToggleMouse = toggleMouse;
        Settings.HotkeyScrollUp = scrollUp;
        Settings.HotkeyScrollDown = scrollDown;

        if (Settings.MaxSegmentSeconds is < 10 or > 110)
        {
            ValidationMessage = "Длина аудиосегмента должна быть от 10 до 110 секунд.";
            return false;
        }

        if (requireApiKey)
        {
            var hasKey = !string.IsNullOrWhiteSpace(NewApiKey);
            if (!hasKey)
            {
                try
                {
                    hasKey = !string.IsNullOrWhiteSpace(_secrets.GetApiKey());
                }
                catch (Exception)
                {
                    hasKey = false;
                }
            }

            if (!hasKey)
            {
                ValidationMessage = "Введите API-ключ DeepSeek.";
                return false;
            }
        }

        return true;
    }

    private void LoadTemplateFields()
    {
        TemplateTitle = SelectedTemplateItem?.Title ?? string.Empty;
        TemplateText = SelectedTemplateItem?.Text ?? string.Empty;
        TemplateMessage = string.Empty;
    }

    private void CommitTemplateEdits()
    {
        if (SelectedTemplateItem is { IsBuiltIn: false } item)
        {
            item.Title = string.IsNullOrWhiteSpace(TemplateTitle) ? "Без названия" : TemplateTitle.Trim();
            item.Text = TemplateText.Trim();
            TemplateMessage = string.Empty;
        }
    }

    private void AddTemplate()
    {
        CommitTemplateEdits();
        var template = new PromptTemplate(Guid.NewGuid().ToString("N"), "Новый шаблон", "Опишите, что должна сделать модель.", false);
        var item = new TemplateItemViewModel(template);
        Templates.Add(item);
        SelectedTemplateItem = item;
        TemplateTitle = item.Title;
        TemplateText = item.Text;
        TemplateMessage = "Новый шаблон добавлен. Отредактируйте его и нажмите «Сохранить шаблон».";
    }

    private void SaveTemplate()
    {
        if (SelectedTemplateItem is not { IsBuiltIn: false } item)
        {
            TemplateMessage = "Встроенный шаблон изменить нельзя. Создайте пользовательский шаблон.";
            return;
        }

        if (string.IsNullOrWhiteSpace(TemplateText))
        {
            TemplateMessage = "Текст шаблона не может быть пустым.";
            return;
        }

        item.Title = string.IsNullOrWhiteSpace(TemplateTitle) ? "Без названия" : TemplateTitle.Trim();
        item.Text = TemplateText.Trim();
        TemplateMessage = "Шаблон сохранён. Изменения вступят в силу после нажатия «Сохранить».";
    }

    private void DeleteTemplate()
    {
        if (SelectedTemplateItem is not { IsBuiltIn: false } item)
        {
            TemplateMessage = "Встроенный шаблон удалить нельзя.";
            return;
        }

        Templates.Remove(item);
        SelectedTemplateItem = Templates.FirstOrDefault();
        TemplateMessage = "Пользовательский шаблон удалён. Нажмите «Сохранить», чтобы применить изменения.";
    }

    private static SolidColorBrush CreateBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}

/// <summary>Вспомогательная проверка строк горячих клавиш из окна настроек.</summary>
internal static class HotkeyInput
{
    public static bool IsValid(string? text, out string canonical, out string error)
    {
        canonical = string.Empty;
        if (!HotkeyGesture.TryParse(text, out var gesture, out error) || gesture is null)
        {
            return false;
        }

        canonical = gesture.ToDisplayString();
        error = string.Empty;
        return true;
    }
}
