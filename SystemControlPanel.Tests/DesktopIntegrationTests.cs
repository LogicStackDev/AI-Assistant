using SystemControlPanel.Domain.Models;
using SystemControlPanel.Infrastructure.Audio;
using SystemControlPanel.Infrastructure.Capture;

namespace SystemControlPanel.Tests;

/// <summary>
/// Необязательные проверки на реальном рабочем столе. По умолчанию не выполняются,
/// чтобы обычный прогон тестов не зависел от наличия интерактивного сеанса и аудиоустройств.
/// Запуск: установите SCP_RUN_DESKTOP_TESTS=1 и выполните dotnet test.
/// </summary>
public sealed class DesktopIntegrationTests
{
    private static bool DesktopTestsEnabled =>
        string.Equals(Environment.GetEnvironmentVariable("SCP_RUN_DESKTOP_TESTS"), "1", StringComparison.Ordinal);

    [Fact]
    public async Task ScreenCapture_RealDesktop_ProducesValidPng()
    {
        if (!DesktopTestsEnabled)
        {
            return;
        }

        var capture = new Win32ScreenCapture();
        var monitors = capture.GetMonitors();
        Assert.NotEmpty(monitors);
        Assert.Contains(monitors, m => m.IsPrimary);

        var frame = await capture.CaptureAsync(new ScreenCaptureRequest(CaptureMode.PrimaryMonitor));
        Assert.True(frame.Width > 0);
        Assert.True(frame.Height > 0);
        Assert.Equal(frame.Width * frame.Height * 4, frame.BgraPixels.Length);

        var encoded = new WpfImageEncoder().Encode(frame, 1920);
        Assert.True(encoded.Width <= 1920);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, encoded.PngBytes.Take(4).ToArray());
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, encoded.ThumbnailPngBytes.Take(4).ToArray());
    }

    [Fact]
    public async Task AudioCapture_RealDevice_EnumeratesAndStartsLoopback()
    {
        if (!DesktopTestsEnabled)
        {
            return;
        }

        await using var service = new NAudioAudioCaptureService();
        var outputs = service.GetOutputDevices();
        Assert.NotEmpty(outputs);

        await service.StartAsync(new AudioCaptureOptions(AudioSourceKind.SystemLoopback, null, null, 30, 700, 0.02));
        try
        {
            Assert.True(service.IsCapturing);
            await Task.Delay(500);
        }
        finally
        {
            await service.StopAsync();
        }

        Assert.False(service.IsCapturing);
    }
}
