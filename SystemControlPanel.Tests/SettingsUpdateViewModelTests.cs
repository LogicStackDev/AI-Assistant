using NSubstitute;
using System.Net.Http;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Models;
using SystemControlPanel.Domain.Settings;
using SystemControlPanel.Infrastructure.Ai;
using SystemControlPanel.ViewModels;

namespace SystemControlPanel.Tests;

public sealed class SettingsUpdateViewModelTests
{
    private static SettingsViewModel CreateViewModel(IUpdateService updates, Version currentVersion)
    {
        var secrets = Substitute.For<ISecretStore>();
        secrets.GetApiKey().Returns((string?)null);
        var ai = Substitute.For<IAiProvider>();
        var audio = Substitute.For<IAudioCaptureService>();
        audio.GetOutputDevices().Returns(Array.Empty<AudioDeviceInfo>());
        audio.GetInputDevices().Returns(Array.Empty<AudioDeviceInfo>());
        var screen = Substitute.For<IScreenCapture>();
        screen.GetMonitors().Returns(Array.Empty<MonitorInfo>());

        return new SettingsViewModel(
            new AppSettings(),
            secrets,
            ai,
            new DeepSeekEndpoint(),
            audio,
            screen,
            updates,
            currentVersion);
    }

    [Fact]
    public async Task NewerRelease_EnablesUpdateAndRaisesRestartAfterInstall()
    {
        var updates = new FakeUpdateService
        {
            Release = new AppReleaseInfo(
                new Version(1, 1, 0),
                "v1.1.0",
                "Тестовый релиз",
                "https://github.com/example/releases/tag/v1.1.0",
                new Uri("https://github.com/example/SystemControlPanel.exe"),
                new Uri("https://github.com/example/SHA256SUMS.txt")),
        };
        var vm = CreateViewModel(updates, new Version(1, 0, 7));

        await vm.CheckForUpdatesAsync();

        Assert.Contains("v1.1.0", vm.UpdateStatusText);
        Assert.Equal("Обновить до v1.1.0", vm.UpdateButtonText);
        Assert.True(vm.InstallUpdateCommand.CanExecute(null));

        var restartEvents = 0;
        vm.UpdateReadyToRestart += (_, _) => restartEvents++;

        await vm.InstallUpdateCommand.ExecuteAsync(null);

        Assert.Equal(1, updates.BeginInstallCalls);
        Assert.Equal(@"C:\temp\SystemControlPanel.exe", updates.InstalledPath);
        Assert.Equal(1, restartEvents);
        Assert.Contains("Перезапускаю", vm.UpdateStatusText);
        Assert.Equal(100, vm.UpdateProgress);
    }

    [Fact]
    public async Task LatestVersion_KeepsInstallDisabled()
    {
        var vm = CreateViewModel(new FakeUpdateService(), new Version(1, 1, 0));

        await vm.CheckForUpdatesAsync();

        Assert.Contains("последняя версия", vm.UpdateStatusText);
        Assert.Equal("Обновить", vm.UpdateButtonText);
        Assert.False(vm.InstallUpdateCommand.CanExecute(null));
    }

    [Fact]
    public async Task FailedCheck_ShowsReadableErrorAndKeepsInstallDisabled()
    {
        var updates = new FakeUpdateService { CheckError = new HttpRequestException("network is unavailable") };
        var vm = CreateViewModel(updates, new Version(1, 0, 7));

        await vm.CheckForUpdatesAsync();

        Assert.Contains("Не удалось проверить обновления", vm.UpdateStatusText);
        Assert.Contains("GitHub", vm.UpdateStatusText);
        Assert.False(vm.InstallUpdateCommand.CanExecute(null));
    }

    private sealed class FakeUpdateService : IUpdateService
    {
        public AppReleaseInfo? Release { get; init; }
        public Exception? CheckError { get; init; }
        public int BeginInstallCalls { get; private set; }
        public string? InstalledPath { get; private set; }

        public Task<AppReleaseInfo?> CheckForUpdateAsync(CancellationToken cancellationToken = default)
        {
            return CheckError is not null
                ? Task.FromException<AppReleaseInfo?>(CheckError)
                : Task.FromResult(Release);
        }

        public Task<string> DownloadUpdateAsync(
            AppReleaseInfo release,
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default)
        {
            progress?.Report(100);
            return Task.FromResult(@"C:\temp\SystemControlPanel.exe");
        }

        public void BeginInstall(string downloadedExePath)
        {
            BeginInstallCalls++;
            InstalledPath = downloadedExePath;
        }
    }
}
