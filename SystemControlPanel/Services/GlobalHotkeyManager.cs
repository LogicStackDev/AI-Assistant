using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using SystemControlPanel.Application.Input;

namespace SystemControlPanel.Services;

/// <summary>
/// Регистрирует системные горячие клавиши через Win32 RegisterHotKey и преобразует WM_HOTKEY
/// в события. Не использует хуки клавиатуры и не перехватывает ввод.
/// </summary>
public sealed class GlobalHotkeyManager : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;

    private const int IdScreenshot = 0x4101;
    private const int IdToggleListening = 0x4102;
    private const int IdTogglePanel = 0x4103;
    private const int IdToggleClickThrough = 0x4104;
    private const int IdScrollUp = 0x4105;
    private const int IdScrollDown = 0x4106;

    private readonly List<int> _registered = new();
    private HwndSource? _source;
    private IntPtr _handle;
    private bool _disposed;

    public event EventHandler? ScreenshotPressed;
    public event EventHandler? ToggleListeningPressed;
    public event EventHandler? TogglePanelPressed;
    public event EventHandler? ToggleClickThroughPressed;
    public event EventHandler? ScrollUpPressed;
    public event EventHandler? ScrollDownPressed;

    /// <summary>
    /// Переназначает все горячие клавиши. Возвращает список ошибок для показа пользователю;
    /// уже зарегистрированные ранее сочетания снимаются. Последние параметры опциональны:
    /// null или пустая строка — соответствующая клавиша не регистрируется.
    /// </summary>
    public IReadOnlyList<string> Apply(IntPtr hwnd, string screenshot, string toggleListening, string togglePanel,
        string? toggleClickThrough = null, string? scrollUp = null, string? scrollDown = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var errors = new List<string>();
        if (hwnd == IntPtr.Zero)
        {
            errors.Add("Окно приложения ещё не создано — горячие клавиши не зарегистрированы.");
            return errors;
        }

        if (_source is null || _handle != hwnd)
        {
            _source?.RemoveHook(WndProc);
            _handle = hwnd;
            _source = HwndSource.FromHwnd(hwnd);
            _source?.AddHook(WndProc);
        }

        UnregisterAll();
        Register(IdScreenshot, screenshot, "снимок экрана", errors);
        Register(IdToggleListening, toggleListening, "старт/стоп прослушивания", errors);
        Register(IdTogglePanel, togglePanel, "показать/скрыть панель", errors);
        Register(IdToggleClickThrough, toggleClickThrough, "мышь вкл/выкл для панели", errors);
        Register(IdScrollUp, scrollUp, "прокрутка чата вверх", errors);
        Register(IdScrollDown, scrollDown, "прокрутка чата вниз", errors);
        return errors;
    }

    private void Register(int id, string? text, string purpose, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (!HotkeyGesture.TryParse(text, out var gesture, out var error) || gesture is null)
        {
            errors.Add($"Горячая клавиша для действия «{purpose}»: {error}");
            return;
        }

        if (!RegisterHotKey(_handle, id, gesture.Modifiers | ModNoRepeat, gesture.VirtualKey))
        {
            var code = Marshal.GetLastWin32Error();
            errors.Add($"Не удалось назначить {gesture.ToDisplayString()} для действия «{purpose}» — возможно, сочетание уже занято другим приложением (код {code}).");
            return;
        }

        _registered.Add(id);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmHotkey)
        {
            return IntPtr.Zero;
        }

        switch (wParam.ToInt32())
        {
            case IdScreenshot:
                ScreenshotPressed?.Invoke(this, EventArgs.Empty);
                handled = true;
                break;
            case IdToggleListening:
                ToggleListeningPressed?.Invoke(this, EventArgs.Empty);
                handled = true;
                break;
            case IdTogglePanel:
                TogglePanelPressed?.Invoke(this, EventArgs.Empty);
                handled = true;
                break;
            case IdToggleClickThrough:
                ToggleClickThroughPressed?.Invoke(this, EventArgs.Empty);
                handled = true;
                break;
            case IdScrollUp:
                ScrollUpPressed?.Invoke(this, EventArgs.Empty);
                handled = true;
                break;
            case IdScrollDown:
                ScrollDownPressed?.Invoke(this, EventArgs.Empty);
                handled = true;
                break;
        }

        return IntPtr.Zero;
    }

    private void UnregisterAll()
    {
        if (_handle != IntPtr.Zero)
        {
            foreach (var id in _registered)
            {
                UnregisterHotKey(_handle, id);
            }
        }

        _registered.Clear();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        UnregisterAll();
        _source?.RemoveHook(WndProc);
        _source = null;
        _handle = IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
