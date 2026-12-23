using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SystemControlPanel.Application.Settings;
using SystemControlPanel.ViewModels;
using System.Windows.Interop;
using System.Runtime.InteropServices;

namespace SystemControlPanel.Views;

/// <summary>
/// Главное плавающее окно-панель. Окно исключается из программного захвата экрана
/// (SetWindowDisplayAffinity с WDA_EXCLUDEFROMCAPTURE): при демонстрации экрана
/// в Zoom/Meet/OBS оно не видно, но остаётся на физическом мониторе.
/// Окно не показывается в Alt+Tab (WS_EX_TOOLWINDOW). По умолчанию включён режим
/// click-through (WS_EX_TRANSPARENT + WS_EX_NOACTIVATE): клики и колесо мыши
/// проходят сквозь окно; переключается методом ToggleClickThrough / горячей клавишей.
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly RuntimeSettings _runtime;
    private readonly Action _onExitRequested;
    private readonly DispatcherTimer _scrollTimer;
    private readonly Stopwatch _scrollClock = new();
    private const double SmoothScrollDurationMs = 220;
    private const double SmoothScrollWheelDurationMs = 120;
    private const double SmoothScrollPageFraction = 0.33;
    private const double SmoothScrollWheelFraction = 0.08;
    private const double ScrollBottomTolerance = 24;
    private bool _allowClose;
    private bool _scrollQueued;
    private bool _scrollToEndForced;
    private bool _clickThrough;
    private double _scrollStartOffset;
    private double _scrollTargetOffset;
    private double _scrollDurationMs = SmoothScrollDurationMs;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    private const uint WDA_NONE = 0x00000000;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;      // клики проходят насквозь
    private const int WS_EX_NOACTIVATE = 0x08000000;       // окно не забирает фокус
    private const int WS_EX_TOOLWINDOW = 0x00000080;       // не показывается в Alt+Tab

    public MainWindow(MainViewModel viewModel, RuntimeSettings runtime, Action onExitRequested)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _onExitRequested = onExitRequested ?? throw new ArgumentNullException(nameof(onExitRequested));

        InitializeComponent();
        DataContext = viewModel;
        _scrollTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(15),
        };
        _scrollTimer.Tick += OnScrollAnimationTick;

        _viewModel.ScrollToEndRequested += OnScrollToEndRequested;
        _viewModel.Messages.CollectionChanged += OnMessagesChanged;

        ApplySavedGeometry();
    }

    // WPF вызывает сам перед показом окна, когда HWND уже существует.
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        SetCaptureHidden(true);
        ApplyToolWindow();
        SetClickThrough(true);
    }

    /// <summary>Включает/выключает невидимость окна при захвате экрана.</summary>
    public bool SetCaptureHidden(bool hidden)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return false;

        bool ok = SetWindowDisplayAffinity(hwnd, hidden ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
        if (!ok)
        {
            // обычно false на Windows < 10 2004 или если HWND уже мёртв
            int err = Marshal.GetLastWin32Error();
            System.Diagnostics.Debug.WriteLine($"SetWindowDisplayAffinity failed: {err}");
        }
        return ok;
    }

    /// <summary>Включает/выключает «прозрачность для мыши»: клики проходят сквозь окно.</summary>
    public bool SetClickThrough(bool enabled)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return false;

        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE,
            enabled
                ? ex | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE
                : ex & ~(WS_EX_TRANSPARENT | WS_EX_NOACTIVATE));

        _clickThrough = enabled;
        return true;
    }

    /// <summary>Переключает режим «мышь не реагирует на окно». Возвращает новое состояние.</summary>
    public bool ToggleClickThrough()
    {
        SetClickThrough(!_clickThrough);
        return _clickThrough;
    }

    /// <summary>Отправляет текущее сообщение из поля ввода (для глобального хоткея).</summary>
    public void SendFromHotkey()
    {
        if (_viewModel.SendCommand.CanExecute(null))
        {
            _viewModel.SendCommand.Execute(null);
        }
    }

    /// <summary>Убирает окно из списка Alt+Tab (WS_EX_TOOLWINDOW), независимо от click-through.</summary>
    private bool ApplyToolWindow()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return false;

        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TOOLWINDOW);
        return true;
    }

    /// <summary>Разрешает реальное закрытие окна при выходе из приложения.</summary>
    public void PrepareForExit()
    {
        _allowClose = true;
    }

    private void ApplySavedGeometry()
    {
        var settings = _runtime.Current;
        Width = Clamp(settings.WindowWidth, MinWidth, 3000, 500);
        Height = Clamp(settings.WindowHeight, MinHeight, 3000, 800);

        if (double.IsNaN(settings.WindowLeft) || double.IsNaN(settings.WindowTop))
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = settings.WindowLeft;
        Top = settings.WindowTop;

        var virtualLeft = SystemParameters.VirtualScreenLeft;
        var virtualTop = SystemParameters.VirtualScreenTop;
        var virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
        var virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;
        var intersects = Left < virtualRight && Left + Width > virtualLeft && Top < virtualBottom && Top + Height > virtualTop;
        if (!intersects)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    private static double Clamp(double value, double minimum, double maximum, double fallback)
    {
        if (double.IsNaN(value) || value < minimum || value > maximum)
        {
            return fallback;
        }

        return value;
    }

    private void SaveGeometry()
    {
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (bounds.Width < MinWidth || bounds.Height < MinHeight || double.IsNaN(bounds.Left) || double.IsNaN(bounds.Top))
        {
            return;
        }

        var settings = _runtime.Current;
        settings.WindowLeft = bounds.Left;
        settings.WindowTop = bounds.Top;
        settings.WindowWidth = bounds.Width;
        settings.WindowHeight = bounds.Height;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Страховка: WPF может пересоздать HWND (например, при смене ShowInTaskbar),
        // тогда флаг исключения из захвата, Alt+Tab и click-through слетают — применяем повторно.
        SetCaptureHidden(true);
        ApplyToolWindow();
        SetClickThrough(_clickThrough);
        RequestScrollToEnd();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        StopSmoothScroll();
        _scrollTimer.Tick -= OnScrollAnimationTick;
        _viewModel.ScrollToEndRequested -= OnScrollToEndRequested;
        _viewModel.Messages.CollectionChanged -= OnMessagesChanged;
        _onExitRequested();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        var settings = _runtime.Current;
        if (!_allowClose && settings.MinimizeToTray && settings.ShowTrayIcon)
        {
            // Обычное сворачивание в трей: процесс продолжает работать и виден в диспетчере задач.
            e.Cancel = true;
            Hide();
            return;
        }

        SaveGeometry();
    }

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || IsInteractiveSource(e.OriginalSource))
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // DragMove завершился без активной кнопки мыши.
        }
    }

    /// <summary>Клики по кнопкам и ползунку в заголовке не должны перетаскивать окно.</summary>
    private static bool IsInteractiveSource(object? source)
    {
        var current = source as DependencyObject;
        while (current is not null && current is not Window)
        {
            if (current is System.Windows.Controls.Primitives.ButtonBase
                or Slider
                or System.Windows.Controls.Primitives.TextBoxBase
                or ComboBox
                or System.Windows.Controls.Primitives.ScrollBar)
            {
                return true;
            }

            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private void OnMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu })
        {
            menu.PlacementTarget = (Button)sender;
            menu.DataContext = DataContext;
            menu.IsOpen = true;
        }
    }

    private void OnInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            if (_viewModel.SendCommand.CanExecute(null))
            {
                _viewModel.SendCommand.Execute(null);
            }
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _viewModel.IsGenerating)
        {
            _viewModel.StopCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RequestScrollToEnd(force: true);
    }

    private void OnScrollToEndRequested(object? sender, EventArgs e)
    {
        RequestScrollToEnd();
    }

    private void RequestScrollToEnd(bool force = false)
    {
        if (force)
        {
            _scrollToEndForced = true;
        }

        if (!_scrollToEndForced && (IsSmoothScrolling || !IsNearBottom()))
        {
            return;
        }

        if (_scrollQueued)
        {
            return;
        }

        _scrollQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _scrollQueued = false;
            var forced = _scrollToEndForced;
            _scrollToEndForced = false;
            if (!forced && (IsSmoothScrolling || !IsNearBottom()))
            {
                return;
            }

            StopSmoothScroll();
            ChatScroll.ScrollToEnd();
        }));
    }

    private bool IsNearBottom()
    {
        return ChatScroll.ScrollableHeight <= 0
               || ChatScroll.VerticalOffset >= ChatScroll.ScrollableHeight - ScrollBottomTolerance;
    }

    private bool IsSmoothScrolling => _scrollClock.IsRunning;

    /// <summary>Плавно прокручивает ленту чата на страницу вверх (глобальная горячая клавиша).</summary>
    public void ScrollChatUp()
    {
        SmoothScrollBy(-ChatScroll.ViewportHeight * SmoothScrollPageFraction);
    }

    /// <summary>Плавно прокручивает ленту чата на страницу вниз (глобальная горячая клавиша).</summary>
    public void ScrollChatDown()
    {
        SmoothScrollBy(ChatScroll.ViewportHeight * SmoothScrollPageFraction);
    }

    /// <summary>Плавно прокручивает ленту на долю оборота колеса; один щелчок — 8 % видимой области.</summary>
    public void ScrollChatByWheel(int wheelDelta)
    {
        if (wheelDelta == 0)
        {
            return;
        }

        var notches = wheelDelta / 120.0;
        SmoothScrollBy(-notches * ChatScroll.ViewportHeight * SmoothScrollWheelFraction, SmoothScrollWheelDurationMs);
    }

    private void SmoothScrollBy(double delta, double durationMs = SmoothScrollDurationMs)
    {
        if (double.IsNaN(delta) || Math.Abs(delta) < 0.5)
        {
            return;
        }

        var current = ChatScroll.VerticalOffset;
        var target = Math.Clamp(current + delta, 0, Math.Max(0, ChatScroll.ScrollableHeight));
        if (Math.Abs(target - current) < 0.5)
        {
            StopSmoothScroll();
            return;
        }

        _scrollStartOffset = current;
        _scrollTargetOffset = target;
        _scrollDurationMs = durationMs;
        _scrollClock.Restart();
        if (!_scrollTimer.IsEnabled)
        {
            _scrollTimer.Start();
        }
    }

    private void OnScrollAnimationTick(object? sender, EventArgs e)
    {
        var progress = Math.Clamp(_scrollClock.Elapsed.TotalMilliseconds / _scrollDurationMs, 0, 1);
        if (progress >= 1)
        {
            var target = _scrollTargetOffset;
            StopSmoothScroll();
            ChatScroll.ScrollToVerticalOffset(target);
            return;
        }

        var eased = 1 - Math.Pow(1 - progress, 3);
        var offset = _scrollStartOffset + ((_scrollTargetOffset - _scrollStartOffset) * eased);
        ChatScroll.ScrollToVerticalOffset(offset);
    }

    private void StopSmoothScroll()
    {
        _scrollTimer.Stop();
        _scrollClock.Stop();
    }

    private void OnChatScrollPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == (ModifierKeys.Control | ModifierKeys.Alt))
        {
            ScrollChatByWheel(e.Delta);
            e.Handled = true;
            return;
        }

        StopSmoothScroll();
    }

    private void OnChatScrollPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        StopSmoothScroll();
    }
}
