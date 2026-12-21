namespace SystemControlPanel.Domain.Models;

/// <summary>Что именно захватывает пользователь.</summary>
public enum CaptureMode
{
    ActiveMonitor,
    PrimaryMonitor,
    SelectedMonitor,
    ActiveWindow,
    Region,
}

/// <summary>Прямоугольник в физических пикселях рабочего стола.</summary>
public sealed record ScreenRect(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>Параметры захвата экрана.</summary>
public sealed record ScreenCaptureRequest(CaptureMode Mode, int MonitorIndex = 0, ScreenRect? Region = null);

/// <summary>Сырой кадр в формате BGRA (32 бита на пиксель, верхняя строка первая).</summary>
public sealed record RawScreenFrame(byte[] BgraPixels, int Width, int Height);

/// <summary>Кадр, подготовленный к отправке: PNG для модели и PNG-миниатюра для ленты и истории.</summary>
public sealed record EncodedImage(byte[] PngBytes, byte[] ThumbnailPngBytes, int Width, int Height);

/// <summary>Сведения о мониторе.</summary>
public sealed record MonitorInfo(int Index, string Name, ScreenRect Bounds, bool IsPrimary);
