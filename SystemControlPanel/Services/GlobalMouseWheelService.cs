using System;
using System.Runtime.InteropServices;
using Serilog;

namespace SystemControlPanel.Services;

/// <summary>Аргументы глобального события колеса мыши с зажатыми Ctrl и Alt.</summary>
public sealed class GlobalMouseWheelEventArgs(int delta) : EventArgs
{
    /// <summary>Положительное значение — колесо от пользователя (вверх), отрицательное — к пользователю (вниз).</summary>
    public int Delta { get; } = delta;
}

/// <summary>
/// Глобально отслеживает Ctrl+Alt+колесо мыши через низкоуровневый хук.
/// Остальные события мыши не изменяются и передаются следующему обработчику.
/// Устанавливать и освобождать нужно в UI-потоке с работающим циклом сообщений.
/// </summary>
public sealed class GlobalMouseWheelService : IDisposable
{
    private const int WhMouseLl = 14;
    private const int WmMouseWheel = 0x020A;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;
    private static readonly ILogger Log = Serilog.Log.ForContext<GlobalMouseWheelService>();

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    private LowLevelMouseProc? _hookProc;
    private IntPtr _hook;
    private bool _disposed;

    public event EventHandler<GlobalMouseWheelEventArgs>? WheelScrolled;

    /// <summary>Устанавливает глобальный хук. Возвращает false, если Windows не разрешила установку.</summary>
    public bool Install()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_hook != IntPtr.Zero)
        {
            return true;
        }

        _hookProc = HookCallback;
        _hook = SetWindowsHookEx(WhMouseLl, _hookProc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            _hookProc = null;
            Log.Warning("Не удалось установить глобальный хук колеса мыши (Win32 {Error})", error);
            return false;
        }

        Log.Information("Global Ctrl+Alt+mouse wheel hook installed");
        return true;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0
            && wParam == (IntPtr)WmMouseWheel
            && (GetAsyncKeyState(VkControl) & 0x8000) != 0
            && (GetAsyncKeyState(VkMenu) & 0x8000) != 0)
        {
            try
            {
                var data = Marshal.PtrToStructure<MouseHookData>(lParam);
                var delta = unchecked((short)((data.MouseData >> 16) & 0xFFFF));
                if (delta != 0)
                {
                    WheelScrolled?.Invoke(this, new GlobalMouseWheelEventArgs(delta));
                    return (IntPtr)1;
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Ошибка обработки глобального колеса мыши");
            }
        }

        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_hook != IntPtr.Zero)
        {
            if (!UnhookWindowsHookEx(_hook))
            {
                Log.Warning("Не удалось снять глобальный хук колеса мыши (Win32 {Error})", Marshal.GetLastWin32Error());
            }

            _hook = IntPtr.Zero;
        }

        _hookProc = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseHookData
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
