namespace SystemControlPanel.Domain.Models;

/// <summary>Источник захватываемого звука.</summary>
public enum AudioSourceKind
{
    SystemLoopback,
    Microphone,
    Both,
}

/// <summary>Устройство ввода или вывода звука.</summary>
public sealed record AudioDeviceInfo(string Id, string Name, bool IsDefault);

/// <summary>Параметры сеанса прослушивания.</summary>
public sealed record AudioCaptureOptions(
    AudioSourceKind Source,
    string? LoopbackDeviceId,
    string? MicrophoneDeviceId,
    int MaxSegmentSeconds,
    int SilenceTimeoutMs,
    double VadThreshold);

/// <summary>Готовый аудиофрагмент в формате WAV 16-bit PCM, 16 кГц, моно.</summary>
public sealed record AudioSegment(byte[] WavBytes, TimeSpan StartOffset, TimeSpan Duration);
