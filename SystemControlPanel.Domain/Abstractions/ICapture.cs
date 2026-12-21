using SystemControlPanel.Domain.Models;

namespace SystemControlPanel.Domain.Abstractions;

/// <summary>Захват изображения рабочего стола и сведения о мониторах.</summary>
public interface IScreenCapture
{
    /// <summary>Список активных мониторов, основной — первым.</summary>
    IReadOnlyList<MonitorInfo> GetMonitors();

    /// <summary>Захватывает кадр согласно запросу. Для режима Region требуется заданный прямоугольник.</summary>
    Task<RawScreenFrame> CaptureAsync(ScreenCaptureRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Кодирование кадра для отправки в модель и для миниатюры в ленте.</summary>
public interface IImageEncoder
{
    /// <summary>Ограничивает длинную сторону кадра и кодирует PNG основного изображения и PNG-миниатюры.</summary>
    EncodedImage Encode(RawScreenFrame frame, int maxLongSide);
}
