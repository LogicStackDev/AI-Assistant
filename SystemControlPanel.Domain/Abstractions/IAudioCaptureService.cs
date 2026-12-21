using SystemControlPanel.Domain.Models;

namespace SystemControlPanel.Domain.Abstractions;

public sealed class AudioSegmentEventArgs(AudioSegment segment) : EventArgs
{
    public AudioSegment Segment { get; } = segment;
}

public sealed class AudioCaptureFaultedEventArgs(Exception error) : EventArgs
{
    public Exception Error { get; } = error;
}

/// <summary>
/// Захват системного звука (WASAPI loopback) и микрофона с сегментацией речи.
/// Реализация не сохраняет сырое аудио на диск: наружу выдаются только WAV-сегменты.
/// </summary>
public interface IAudioCaptureService : IAsyncDisposable
{
    bool IsCapturing { get; }

    /// <summary>Готовый сегмент речи (WAV 16-bit PCM, 16 кГц, моно). Событие может приходить из фонового потока.</summary>
    event EventHandler<AudioSegmentEventArgs>? SegmentReady;

    /// <summary>Неожиданная остановка записи (например, устройство отключено).</summary>
    event EventHandler<AudioCaptureFaultedEventArgs>? Faulted;

    IReadOnlyList<AudioDeviceInfo> GetOutputDevices();
    IReadOnlyList<AudioDeviceInfo> GetInputDevices();

    Task StartAsync(AudioCaptureOptions options, CancellationToken cancellationToken = default);
    Task StopAsync();
}
