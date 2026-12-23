using System;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Serilog;
using SystemControlPanel.Application.Audio;
using SystemControlPanel.Application.Settings;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Settings;
using SystemControlPanel.Infrastructure.Ai;
using SystemControlPanel.Infrastructure.Audio;
using SystemControlPanel.Infrastructure.Capture;
using SystemControlPanel.Infrastructure.Persistence;
using SystemControlPanel.Infrastructure.Updates;
using SystemControlPanel.Services;
using SystemControlPanel.ViewModels;
using SystemControlPanel.Views;

namespace SystemControlPanel;

/// <summary>
/// Точка входа и композиционный корень приложения. Собирает зависимости вручную,
/// управляет жизненным циклом окна, трея, горячих клавиш и корректным завершением.
/// </summary>
public partial class App : System.Windows.Application
{
    private MainWindow? _mainWindow;
    private MainViewModel? _mainViewModel;
    private RuntimeSettings? _runtime;
    private ISettingsStore? _settingsStore;
    private ISecretStore? _secrets;
    private IAiProvider? _aiProvider;
    private IHistoryRepository? _history;
    private IAudioCaptureService? _audioCapture;
    private IScreenCapture? _screenCapture;
    private TranscriptionQueue? _transcriptions;
    private DeepSeekEndpoint? _endpoint;
    private IUpdateService? _updateService;
    private HttpClient? _chatHttpClient;
    private HttpClient? _asrHttpClient;
    private GlobalHotkeyManager? _hotkeys;
    private GlobalMouseWheelService? _mouseWheel;
    private TrayIconService? _tray;
    private DispatcherTimer? _purgeTimer;
    private bool _settingsOpen;
    private bool _shuttingDown;
    private bool _exitRequested;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (UpdateInstaller.IsApplyInvocation(e.Args))
        {
            await ApplyUpdateAndShutdownAsync(e.Args).ConfigureAwait(true);
            return;
        }

        ConfigureLogging();
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        try
        {
            await InitializeAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Не удалось запустить приложение");
            MessageBox.Show(
                "Не удалось запустить приложение.\n\n" + ex.Message +
                "\n\nПодробности записаны в лог: " + AppPaths.LogsDirectory,
                "ИИ-ассистент", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private async Task ApplyUpdateAndShutdownAsync(string[] args)
    {
        UpdateInstallResult result;
        try
        {
            result = await UpdateInstaller.RunAsync(args).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            result = new UpdateInstallResult(false, ex.Message);
        }

        if (!result.Success)
        {
            MessageBox.Show(
                "Не удалось установить обновление.\n\n" + result.ErrorMessage +
                "\n\nЗапустите SystemControlPanel.exe вручную.",
                "Обновление",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        Shutdown(result.Success ? 0 : 1);
    }

    private static void ConfigureLogging()
    {
        Directory.CreateDirectory(AppPaths.LogsDirectory);
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.FromLogContext()
            .WriteTo.File(
                Path.Combine(AppPaths.LogsDirectory, "log-.txt"),
                rollingInterval: RollingInterval.Day,
                fileSizeLimitBytes: 10L * 1024 * 1024,
                rollOnFileSizeLimit: true,
                retainedFileCountLimit: 5,
                shared: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
        Log.Information("Application starting. Version {Version}", typeof(App).Assembly.GetName().Version);
    }

    private async Task InitializeAsync()
    {
        _settingsStore = new JsonSettingsStore();
        var settings = await _settingsStore.LoadAsync().ConfigureAwait(true);
        _runtime = new RuntimeSettings(settings);

        _endpoint = new DeepSeekEndpoint();
        _updateService = new GitHubUpdateService(currentVersion: typeof(App).Assembly.GetName().Version);
        if (DeepSeekEndpoint.TryValidate(settings.BaseUrl, out var normalizedUrl, out _))
        {
            _endpoint.BaseUrl = normalizedUrl;
        }
        else
        {
            settings.BaseUrl = DeepSeekEndpoint.DefaultBaseUrl;
            _endpoint.BaseUrl = DeepSeekEndpoint.DefaultBaseUrl;
        }

        _secrets = new WindowsCredentialSecretStore();
        _chatHttpClient = CreateHttpClient();
        _asrHttpClient = CreateHttpClient();
        var clientOptions = new DeepSeekClientOptions();
        _aiProvider = new DeepSeekChatProvider(_chatHttpClient, _endpoint, _secrets, clientOptions);
        var transcriber = new DeepSeekAsrTranscriber(_asrHttpClient, _endpoint, _secrets, clientOptions);

        var protector = new DpapiDataProtector();
        _history = new SqliteHistoryRepository(AppPaths.HistoryDatabaseFile, protector);
        await _history.InitializeAsync().ConfigureAwait(true);
        await PurgeOldHistoryAsync().ConfigureAwait(true);

        // Просроченная история удаляется при запуске и затем раз в сутки, пока приложение работает.
        _purgeTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromHours(24) };
        _purgeTimer.Tick += async (_, _) => await PurgeOldHistoryAsync().ConfigureAwait(true);
        _purgeTimer.Start();

        _audioCapture = new NAudioAudioCaptureService();
        _screenCapture = new Win32ScreenCapture();
        var imageEncoder = new WpfImageEncoder();
        _transcriptions = new TranscriptionQueue(transcriber, maxConcurrency: 2);
        var regionSelector = new ScreenRegionSelector(() => _mainWindow, Dispatcher);

        _mainViewModel = new MainViewModel(
            _runtime,
            _secrets,
            _aiProvider,
            _screenCapture,
            imageEncoder,
            _audioCapture,
            _history,
            regionSelector,
            _transcriptions,
            Dispatcher);
        _mainViewModel.Initialize();
        _mainViewModel.SettingsRequested += OnSettingsRequested;
        _mainViewModel.HistoryRequested += OnHistoryRequested;
        _mainViewModel.HideRequested += (_, _) => _mainWindow?.Hide();
        _mainViewModel.ExitRequested += (_, _) => _ = ExitAsync();
        _mainViewModel.PropertyChanged += OnMainViewModelPropertyChanged;

        _mainWindow = new MainWindow(_mainViewModel, _runtime, OnExitRequestedFromWindow);
        _mainWindow.Show();

        _hotkeys = new GlobalHotkeyManager();
        _hotkeys.ScreenshotPressed += (_, _) => RunSafe(() => _mainViewModel?.CaptureAndSendScreenshotAsync() ?? Task.CompletedTask, "горячая клавиша скриншота");
        _hotkeys.ToggleListeningPressed += (_, _) => RunSafe(() => _mainViewModel?.ToggleListeningAsync() ?? Task.CompletedTask, "горячая клавиша прослушивания");
        _hotkeys.TogglePanelPressed += (_, _) => TogglePanelVisibility();
        _hotkeys.ToggleClickThroughPressed += (_, _) => ToggleClickThrough();
        _hotkeys.ScrollUpPressed += (_, _) => _mainWindow?.ScrollChatUp();
        _hotkeys.ScrollDownPressed += (_, _) => _mainWindow?.ScrollChatDown();


        _tray = new TrayIconService();
        _tray.ShowRequested += (_, _) => ShowPanel();
        _tray.SettingsRequested += (_, _) => OnSettingsRequested(this, EventArgs.Empty);
        _tray.ExitRequested += (_, _) => _ = ExitAsync();

        _mouseWheel = new GlobalMouseWheelService();
        _mouseWheel.WheelScrolled += OnGlobalMouseWheel;
        _mouseWheel.Install();

        ApplyTrayVisibility();
        _tray.SetListening(_mainViewModel.IsListening);
        ApplyHotkeys(showMessage: true);

        if (!_runtime.Current.FirstRunCompleted)
        {
            var firstRun = new FirstRunWindow(_secrets, _aiProvider, _endpoint, _runtime.Current.BaseUrl)
            {
                Owner = _mainWindow,
            };
            firstRun.ShowDialog();

            _runtime.Current.FirstRunCompleted = true;
            await _settingsStore.SaveAsync(_runtime.Current).ConfigureAwait(true);
            _mainViewModel.OnSettingsChanged();
        }

        Log.Information("Startup complete");
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.All,
        };
        return new HttpClient(handler, disposeHandler: true) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    }

    private void OnMainViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsListening) && _mainViewModel is not null)
        {
            _tray?.SetListening(_mainViewModel.IsListening);
        }
    }

    private void OnGlobalMouseWheel(object? sender, GlobalMouseWheelEventArgs e)
    {
        _mainWindow?.ScrollChatByWheel(e.Delta);
    }

    private void ApplyTrayVisibility()
    {
        if (_tray is null || _runtime is null)
        {
            return;
        }

        _tray.SetVisible(_runtime.Current.ShowTrayIcon);
    }

    private void ApplyHotkeys(bool showMessage)
    {
        if (_mainWindow is null || _hotkeys is null || _runtime is null)
        {
            return;
        }

        var handle = new WindowInteropHelper(_mainWindow).Handle;
        if (handle == IntPtr.Zero)
        {
            Log.Warning("Окно ещё не имеет HWND — горячие клавиши не зарегистрированы");
            return;
        }

        var settings = _runtime.Current;
        var errors = _hotkeys.Apply(handle,
            settings.HotkeyScreenshot,
            settings.HotkeyToggleListening,
            settings.HotkeyTogglePanel,
            settings.HotkeyToggleMouse,
            settings.HotkeyScrollUp,
            settings.HotkeyScrollDown);

        if (errors.Count == 0)
        {
            Log.Information("Global hotkeys registered: {Screenshot}, {Listening}, {Panel}, {Mouse}, {ScrollUp}, {ScrollDown}", settings.HotkeyScreenshot, settings.HotkeyToggleListening, settings.HotkeyTogglePanel, settings.HotkeyToggleMouse, settings.HotkeyScrollUp, settings.HotkeyScrollDown);
            return;
        }

        foreach (var error in errors)
        {
            Log.Warning("Hotkey registration problem: {Error}", error);
        }

        if (showMessage)
        {
            MessageBox.Show(
                _mainWindow,
                string.Join("\n", errors) + "\n\nНазначьте другие сочетания в «Настройки → Горячие клавиши».",
                "Горячие клавиши",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private bool ShowPanel()
    {
        if (_mainWindow is null)
        {
            return false;
        }

        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }

        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }

        _mainWindow.Activate();
        return true;
    }

    private void ToggleClickThrough()
    {
        if (_mainWindow is null)
        {
            return;
        }

        // Переключаем режим молча, без всплывающих уведомлений и сообщений в трее.
        _ = _mainWindow.ToggleClickThrough();
    }

    private void TogglePanelVisibility()
    {
        if (_mainWindow is null)
        {
            return;
        }

        if (_mainWindow.IsVisible)
        {
            _mainWindow.Hide();
        }
        else
        {
            ShowPanel();
        }
    }

    private void OnSettingsRequested(object? sender, EventArgs e)
    {
        if (_settingsOpen || _mainWindow is null || _runtime is null || _secrets is null || _aiProvider is null || _endpoint is null || _audioCapture is null || _screenCapture is null)
        {
            return;
        }

        _settingsOpen = true;
        try
        {
            var draft = _runtime.Current.Clone();
            var viewModel = new SettingsViewModel(draft, _secrets, _aiProvider, _endpoint, _audioCapture, _screenCapture, _updateService);
            var restartForUpdate = false;
            var settingsOpen = true;
            viewModel.Saved += async (_, _) => await ApplySavedSettingsAsync(viewModel.Settings).ConfigureAwait(true);
            var window = new SettingsWindow(viewModel) { Owner = _mainWindow };
            viewModel.UpdateReadyToRestart += (_, _) =>
            {
                if (settingsOpen)
                {
                    restartForUpdate = true;
                    window.Close();
                }
                else
                {
                    _ = ExitAsync();
                }
            };
            _ = viewModel.CheckForUpdatesAsync();
            window.ShowDialog();
            settingsOpen = false;
            _mainViewModel?.OnSettingsChanged();
            if (restartForUpdate)
            {
                _ = ExitAsync();
                return;
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Не удалось открыть окно настроек");
            MessageBox.Show(_mainWindow, "Не удалось открыть настройки: " + ex.Message, "Настройки", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _settingsOpen = false;
        }
    }

    private async Task ApplySavedSettingsAsync(AppSettings saved)
    {
        try
        {
            saved.Normalize();
            if (_runtime is null || _settingsStore is null || _endpoint is null)
            {
                return;
            }

            if (DeepSeekEndpoint.TryValidate(saved.BaseUrl, out var url, out _))
            {
                _endpoint.BaseUrl = url;
            }

            _runtime.Replace(saved);
            await _settingsStore.SaveAsync(saved).ConfigureAwait(true);
            _mainViewModel?.OnSettingsChanged();
            ApplyTrayVisibility();
            if (_mainViewModel is not null)
            {
                _tray?.SetListening(_mainViewModel.IsListening);
            }

            ApplyHotkeys(showMessage: true);
            await PurgeOldHistoryAsync().ConfigureAwait(true);
            Log.Information("Settings saved");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Не удалось применить настройки");
            if (_mainWindow is not null)
            {
                MessageBox.Show(_mainWindow, "Не удалось сохранить настройки: " + ex.Message, "Настройки", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private async Task PurgeOldHistoryAsync()
    {
        if (_history is null || _runtime is null)
        {
            return;
        }

        var days = _runtime.Current.HistoryRetentionDays;
        if (days <= 0)
        {
            return;
        }

        try
        {
            var removed = await _history.PurgeOlderThanAsync(DateTimeOffset.UtcNow.AddDays(-days)).ConfigureAwait(true);
            if (removed > 0)
            {
                Log.Information("Purged {Count} old dialogs (retention {Days} days)", removed, days);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Не удалось очистить устаревшую историю");
        }
    }

    private void OnHistoryRequested(object? sender, EventArgs e)
    {
        if (_mainWindow is null || _history is null || _mainViewModel is null)
        {
            return;
        }

        try
        {
            var window = new HistoryWindow(_history, _mainViewModel) { Owner = _mainWindow };
            window.ShowDialog();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Не удалось открыть окно истории");
            MessageBox.Show(_mainWindow, "Не удалось открыть историю: " + ex.Message, "История", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RunSafe(Func<Task> action, string operation)
    {
        _ = RunSafeAsync(action, operation);
    }

    private static async Task RunSafeAsync(Func<Task> action, string operation)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Ошибка операции: {Operation}", operation);
        }
    }

    private void OnExitRequestedFromWindow()
    {
        if (_exitRequested || _shuttingDown)
        {
            return;
        }

        _exitRequested = true;
        _ = ExitAsync();
    }

    private async Task ExitAsync()
    {
        if (_shuttingDown)
        {
            return;
        }

        _shuttingDown = true;
        Log.Information("Application exit requested");
        try
        {
            if (_purgeTimer is not null)
            {
                _purgeTimer.Stop();
                _purgeTimer = null;
            }

            if (_mainViewModel is not null)
            {
                await _mainViewModel.ShutdownAsync().ConfigureAwait(true);
            }

            if (_audioCapture is not null)
            {
                await _audioCapture.DisposeAsync().ConfigureAwait(true);
            }

            if (_hotkeys is not null)
            {
                _hotkeys.Dispose();
                _hotkeys = null;
            }

            if (_mouseWheel is not null)
            {
                _mouseWheel.WheelScrolled -= OnGlobalMouseWheel;
                _mouseWheel.Dispose();
                _mouseWheel = null;
            }

            if (_tray is not null)
            {
                _tray.Dispose();
                _tray = null;
            }

            if (_runtime is not null && _settingsStore is not null)
            {
                await _settingsStore.SaveAsync(_runtime.Current).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Ошибка при завершении работы");
        }
        finally
        {
            try
            {
                _mainWindow?.PrepareForExit();
                _mainWindow?.Close();
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Ошибка закрытия главного окна");
            }

            Shutdown();
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Необработанное исключение UI-потока");
        e.Handled = true;
        try
        {
            MessageBox.Show(
                "Непредвиденная ошибка приложения.\n\n" + e.Exception.Message +
                "\n\nПодробности записаны в лог: " + AppPaths.LogsDirectory +
                "\nРекомендуется перезапустить приложение.",
                "ИИ-ассистент", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception)
        {
            // Показ сообщения не должен приводить к повторному исключению.
        }
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        try
        {
            Log.Fatal(e.ExceptionObject as Exception, "Необработанное исключение домена приложения");
            Log.CloseAndFlush();
        }
        catch (Exception)
        {
            // Логирование при аварийном завершении — best effort.
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            if (!_shuttingDown && _runtime is not null && _settingsStore is not null)
            {
                _settingsStore.SaveAsync(_runtime.Current).GetAwaiter().GetResult();
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Не удалось сохранить настройки при выходе");
        }

        try
        {
            _hotkeys?.Dispose();
            _mouseWheel?.Dispose();
            _tray?.Dispose();
            _chatHttpClient?.Dispose();
            _asrHttpClient?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Ошибка освобождения ресурсов при выходе");
        }

        Log.Information("Application exited");
        Log.CloseAndFlush();
        base.OnExit(e);
    }
}
