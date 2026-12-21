using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using NSubstitute;
using SystemControlPanel.Application.Abstractions;
using SystemControlPanel.Application.Audio;
using SystemControlPanel.Application.Settings;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Models;
using SystemControlPanel.Domain.Settings;
using SystemControlPanel.Infrastructure.Ai;
using SystemControlPanel.ViewModels;
using SystemControlPanel.Views;

namespace SystemControlPanel.Tests;

/// <summary>
/// Проверяет, что XAML-окна приложения загружаются с ресурсами тёмной темы и шаблонами элементов
/// (ловит ошибки StaticResource и ControlTemplate, которые компилятор XAML не всегда обнаруживает).
/// Окна показываются за пределами экрана и сразу закрываются.
/// </summary>
public sealed class WindowSmokeTests
{
    private const int GwlExStyle = -20;
    private const int WsExLayered = 0x00080000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [Fact]
    public void Windows_LoadWithDarkThemeAndOpacityBinding()
    {
        Exception? failure = null;
        using var done = new ManualResetEventSlim(false);

        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();

                var secrets = Substitute.For<ISecretStore>();
                secrets.GetApiKey().Returns((string?)null);
                var ai = Substitute.For<IAiProvider>();
                var audio = Substitute.For<IAudioCaptureService>();
                audio.GetOutputDevices().Returns(Array.Empty<AudioDeviceInfo>());
                audio.GetInputDevices().Returns(Array.Empty<AudioDeviceInfo>());
                var screen = Substitute.For<IScreenCapture>();
                screen.GetMonitors().Returns(Array.Empty<MonitorInfo>());
                var history = Substitute.For<IHistoryRepository>();
                history.GetDialogsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<DialogSummary>>(Array.Empty<DialogSummary>()));
                var region = Substitute.For<IRegionSelector>();
                var endpoint = new DeepSeekEndpoint();
                var runtime = new RuntimeSettings(new AppSettings());

                using var queue = new TranscriptionQueue(Substitute.For<ITranscriber>());
                var mainVm = new MainViewModel(
                    runtime, secrets, ai, screen, Substitute.For<IImageEncoder>(), audio, history, region, queue, Dispatcher.CurrentDispatcher);

                var settingsVm = new SettingsViewModel(runtime.Current.Clone(), secrets, ai, endpoint, audio, screen);
                var settingsWindow = new SettingsWindow(settingsVm);
                var firstRun = new FirstRunWindow(secrets, ai, endpoint, runtime.Current.BaseUrl);
                var historyWindow = new HistoryWindow(history, mainVm);
                var mainWindow = new MainWindow(mainVm, runtime, () => { });
                var regionWindow = new RegionSelectionWindow();

                // Загружаем и отрисовываем тёмную тему: все вкладки настроек, главное окно, мастер и история.
                ShowOffscreen(settingsWindow);
                var tabs = (TabControl)settingsWindow.FindName("SettingsTabs");
                foreach (var tab in tabs.Items)
                {
                    tabs.SelectedItem = tab;
                    settingsWindow.UpdateLayout();
                }

                settingsWindow.Close();

                // Настоящая прозрачность WPF требует AllowsTransparency=True: окно становится layered-окном,
                // сквозь которое видно рабочий стол и приложения под ним.
                Assert.True(mainWindow.AllowsTransparency);
                ShowOffscreen(mainWindow);
                var mainHandle = new WindowInteropHelper(mainWindow).Handle;
                Assert.NotEqual(IntPtr.Zero, mainHandle);
                Assert.NotEqual(0, GetWindowLong(mainHandle, GwlExStyle) & WsExLayered);

                // Проверяем именно ползунок в заголовке: его значение должно доходить до VM и до Opacity окна.
                var opacitySlider = Assert.IsType<Slider>(mainWindow.FindName("OpacitySlider"));
                opacitySlider.Value = 45;
                mainWindow.UpdateLayout();
                Assert.Equal(45, mainVm.WindowOpacityPercent);
                Assert.InRange(mainWindow.Opacity, 0.44, 0.46);

                opacitySlider.Value = 100;
                mainWindow.UpdateLayout();
                Assert.Equal(100, mainVm.WindowOpacityPercent);
                Assert.InRange(mainWindow.Opacity, 0.99, 1.001);
                mainWindow.Close();

                ShowOffscreen(firstRun);
                firstRun.Close();

                ShowOffscreen(historyWindow);
                historyWindow.UpdateLayout();
                historyWindow.Close();

                Assert.NotNull(regionWindow.Content);
                regionWindow.Close();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                done.Set();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        Assert.True(done.Wait(TimeSpan.FromSeconds(30)), "Загрузка окон не завершилась за 30 секунд.");
        Assert.Null(failure);
    }

    private static void ShowOffscreen(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -30000;
        window.Top = -30000;
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.Show();
        window.UpdateLayout();
    }
}
