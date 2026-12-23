using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Models;

namespace SystemControlPanel.Infrastructure.Capture;

/// <summary>
/// Захват экрана средствами GDI (BitBlt). Реализация v1.0 намеренно простая и предсказуемая;
/// Windows.Graphics.Capture запланирован как оптимизация следующих версий (см. docs/adr).
/// Приложение не пытается обойти защиту DRM или защищённых окон: такие области могут
/// получиться чёрными, о чём сказано в руководстве пользователя.
/// </summary>
public sealed class Win32ScreenCapture : IScreenCapture
{
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const uint SrcCopy = 0x00CC0020;
    private const uint CaptureBlt = 0x40000000;
    private const uint MonitorInfoPrimary = 1;
    private const uint DibRgbColors = 0;
    private const uint BiRgb = 0;
    private const uint GwHwndNext = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfoNative
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointNative
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref NativeRect rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfoNative lpmi);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PointNative point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int width, int height, IntPtr hdcSrc, int xSrc, int ySrc, uint rop);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint start, uint cLines, [Out] byte[] lpvBits, ref BitmapInfo lpbmi, uint usage);

    /// <inheritdoc />
    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var raw = new List<(NativeRect Bounds, bool IsPrimary)>();
        MonitorEnumProc callback = (IntPtr monitor, IntPtr hdc, ref NativeRect clip, IntPtr data) =>
        {
            var info = new MonitorInfoNative { Size = Marshal.SizeOf<MonitorInfoNative>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                raw.Add((info.Monitor, (info.Flags & MonitorInfoPrimary) != 0));
            }

            return true;
        };

        if (!EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось получить список мониторов.");
        }

        GC.KeepAlive(callback);

        return raw
            .OrderByDescending(x => x.IsPrimary)
            .ThenBy(x => x.Bounds.Top)
            .ThenBy(x => x.Bounds.Left)
            .Select((x, index) => new MonitorInfo(
                index,
                "Монитор " + (index + 1) + (x.IsPrimary ? " (основной)" : string.Empty),
                ToRect(x.Bounds),
                x.IsPrimary))
            .ToList();
    }

    /// <inheritdoc />
    public Task<RawScreenFrame> CaptureAsync(ScreenCaptureRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() => CaptureCore(request, cancellationToken), cancellationToken);
    }

    private RawScreenFrame CaptureCore(ScreenCaptureRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var monitors = GetMonitors();
        if (monitors.Count == 0)
        {
            throw new InvalidOperationException("Не найден ни один активный монитор.");
        }

        var rect = ResolveRect(request, monitors);
        cancellationToken.ThrowIfCancellationRequested();

        var virtualScreen = new ScreenRect(
            GetSystemMetrics(SmXVirtualScreen),
            GetSystemMetrics(SmYVirtualScreen),
            GetSystemMetrics(SmCxVirtualScreen),
            GetSystemMetrics(SmCyVirtualScreen));

        var left = Math.Max(rect.X, virtualScreen.X);
        var top = Math.Max(rect.Y, virtualScreen.Y);
        var right = Math.Min(rect.X + rect.Width, virtualScreen.X + virtualScreen.Width);
        var bottom = Math.Min(rect.Y + rect.Height, virtualScreen.Y + virtualScreen.Height);
        if (right - left < 1 || bottom - top < 1)
        {
            throw new InvalidOperationException("Выбранная область находится за пределами экрана.");
        }

        return CaptureRectangle(left, top, right - left, bottom - top);
    }

    private static ScreenRect ResolveRect(ScreenCaptureRequest request, IReadOnlyList<MonitorInfo> monitors)
    {
        switch (request.Mode)
        {
            case CaptureMode.PrimaryMonitor:
                return monitors.FirstOrDefault(m => m.IsPrimary)?.Bounds ?? monitors[0].Bounds;

            case CaptureMode.SelectedMonitor:
                return monitors.FirstOrDefault(m => m.Index == request.MonitorIndex)?.Bounds
                       ?? monitors.FirstOrDefault(m => m.IsPrimary)?.Bounds
                       ?? monitors[0].Bounds;

            case CaptureMode.ActiveMonitor:
            {
                var foreground = GetForegroundWindow();
                var rect = TryGetWindowRect(foreground);
                if (rect is not null)
                {
                    var monitor = FindMonitorForRect(rect, monitors);
                    if (monitor is not null)
                    {
                        return monitor.Bounds;
                    }
                }

                return MonitorFromCursor(monitors).Bounds;
            }

            case CaptureMode.ActiveWindow:
            {
                var foreground = GetForegroundWindow();
                if (foreground == IntPtr.Zero)
                {
                    throw new InvalidOperationException("Активное окно недоступно для захвата.");
                }

                _ = GetWindowThreadProcessId(foreground, out var processId);
                if (processId == Environment.ProcessId)
                {
                    // Кнопка «Скриншот» нажата в ассистенте: само окно не снимаем,
                    // а ищем ближайшее видимое окно другого процесса ниже по z-порядку.
                    var previous = FindPreviousExternalWindow(foreground);
                    if (previous == IntPtr.Zero)
                    {
                        // Предыдущего окна нет (например, приложение только запущено) —
                        // сохраняем прежний безопасный запасной вариант: монитор ассистента.
                        var hint = TryGetWindowRect(foreground);
                        return (hint is not null ? FindMonitorForRect(hint, monitors) : null)?.Bounds
                               ?? MonitorFromCursor(monitors).Bounds;
                    }

                    foreground = previous;
                }

                var rect = TryGetWindowRect(foreground);
                if (rect is null || rect.IsEmpty)
                {
                    throw new InvalidOperationException("Активное окно недоступно для захвата.");
                }

                return rect;
            }

            case CaptureMode.Region:
                if (request.Region is null || request.Region.IsEmpty)
                {
                    throw new ArgumentException("Для режима «Область» необходимо передать прямоугольник.", nameof(request));
                }

                return request.Region;

            default:
                throw new ArgumentOutOfRangeException(nameof(request), request.Mode, "Неизвестный режим захвата.");
        }
    }

    private static IntPtr FindPreviousExternalWindow(IntPtr foreground)
    {
        for (var candidate = GetWindow(foreground, GwHwndNext);
             candidate != IntPtr.Zero;
             candidate = GetWindow(candidate, GwHwndNext))
        {
            if (!IsWindowVisible(candidate) || IsIconic(candidate))
            {
                continue;
            }

            _ = GetWindowThreadProcessId(candidate, out var processId);
            if (processId == 0 || processId == Environment.ProcessId || IsShellWindow(candidate))
            {
                continue;
            }

            if (TryGetWindowRect(candidate) is not null)
            {
                return candidate;
            }
        }

        return IntPtr.Zero;
    }

    private static bool IsShellWindow(IntPtr hwnd)
    {
        var buffer = new StringBuilder(64);
        if (GetClassName(hwnd, buffer, buffer.Capacity) == 0)
        {
            return false;
        }

        var className = buffer.ToString();
        return className is "Shell_TrayWnd"
            or "Shell_SecondaryTrayWnd"
            or "Progman"
            or "WorkerW"
            or "Windows.UI.Core.CoreWindow";
    }

    private static ScreenRect? TryGetWindowRect(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || !GetWindowRect(hwnd, out var rect))
        {
            return null;
        }

        var result = ToRect(rect);
        return result.IsEmpty ? null : result;
    }

    private static MonitorInfo? FindMonitorForRect(ScreenRect rect, IReadOnlyList<MonitorInfo> monitors)
    {
        MonitorInfo? best = null;
        long bestArea = 0;
        foreach (var monitor in monitors)
        {
            var area = IntersectionArea(rect, monitor.Bounds);
            if (area > bestArea)
            {
                bestArea = area;
                best = monitor;
            }
        }

        return best;
    }

    private static MonitorInfo MonitorFromCursor(IReadOnlyList<MonitorInfo> monitors)
    {
        if (GetCursorPos(out var point))
        {
            var rect = new ScreenRect(point.X, point.Y, 1, 1);
            var found = FindMonitorForRect(rect, monitors);
            if (found is not null)
            {
                return found;
            }
        }

        return monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    }

    private static long IntersectionArea(ScreenRect a, ScreenRect b)
    {
        var left = Math.Max(a.X, b.X);
        var top = Math.Max(a.Y, b.Y);
        var right = Math.Min(a.X + a.Width, b.X + b.Width);
        var bottom = Math.Min(a.Y + a.Height, b.Y + b.Height);
        return right <= left || bottom <= top ? 0 : (long)(right - left) * (bottom - top);
    }

    private static ScreenRect ToRect(NativeRect rect)
    {
        return new ScreenRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    private static RawScreenFrame CaptureRectangle(int left, int top, int width, int height)
    {
        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            throw new InvalidOperationException("Не удалось получить доступ к экрану.");
        }

        var memoryDc = IntPtr.Zero;
        var bitmap = IntPtr.Zero;
        var oldObject = IntPtr.Zero;
        try
        {
            memoryDc = CreateCompatibleDC(screenDc);
            if (memoryDc == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось создать контекст устройства.");
            }

            bitmap = CreateCompatibleBitmap(screenDc, width, height);
            if (bitmap == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось создать растровое изображение.");
            }

            oldObject = SelectObject(memoryDc, bitmap);
            if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, left, top, SrcCopy | CaptureBlt))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось скопировать изображение экрана.");
            }

            var info = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                    Width = width,
                    Height = -height,
                    Planes = 1,
                    BitCount = 32,
                    Compression = BiRgb,
                },
            };

            var pixels = new byte[checked(width * height * 4)];
            var lines = GetDIBits(memoryDc, bitmap, 0, (uint)height, pixels, ref info, DibRgbColors);
            if (lines == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось прочитать пиксели изображения.");
            }

            // GDI не заполняет альфа-канал; для WPF-кодировщика выставляем непрозрачность.
            for (var i = 3; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
            }

            return new RawScreenFrame(pixels, width, height);
        }
        finally
        {
            if (oldObject != IntPtr.Zero)
            {
                SelectObject(memoryDc, oldObject);
            }

            if (bitmap != IntPtr.Zero)
            {
                DeleteObject(bitmap);
            }

            if (memoryDc != IntPtr.Zero)
            {
                DeleteDC(memoryDc);
            }

            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
