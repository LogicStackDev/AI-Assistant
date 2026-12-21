using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SystemControlPanel.Domain.Models;

namespace SystemControlPanel.Views;

/// <summary>Полноэкранный полупрозрачный оверлей для выбора прямоугольной области захвата.</summary>
public sealed class RegionSelectionWindow : Window
{
    private readonly Canvas _canvas;
    private readonly Border _selection;
    private Point? _start;
    private Point _current;

    public RegionSelectionWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        _canvas = new Canvas
        {
            Background = new SolidColorBrush(Color.FromArgb(0x66, 0x07, 0x0C, 0x18)),
            ClipToBounds = true,
        };
        Content = _canvas;

        _selection = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x5B, 0xA8, 0xFF)),
            BorderThickness = new Thickness(2),
            Background = new SolidColorBrush(Color.FromArgb(0x24, 0x5B, 0xA8, 0xFF)),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        _canvas.Children.Add(_selection);

        var hint = new TextBlock
        {
            Text = "Выделите область мышью  ·  Esc — отмена",
            Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.FromArgb(0xCC, 0x1F, 0x38, 0x64)),
            FontSize = 15,
            Padding = new Thickness(14, 7, 14, 7),
            IsHitTestVisible = false,
        };
        _canvas.Children.Add(hint);
        Canvas.SetLeft(hint, 28);
        Canvas.SetTop(hint, 28);

        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseUp;
        KeyDown += OnKeyDown;
        Loaded += (_, _) =>
        {
            Activate();
            Focus();
            Cursor = Cursors.Cross;
        };
    }

    /// <summary>Выбранная область в физических пикселях экрана; null, если пользователь отменил выбор.</summary>
    public ScreenRect? SelectedRect { get; private set; }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        _start = e.GetPosition(_canvas);
        _current = _start.Value;
        _selection.Visibility = Visibility.Collapsed;
        CaptureMouse();
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_start is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        _current = e.GetPosition(_canvas);
        UpdateSelectionVisual();
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_start is null || e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        _current = e.GetPosition(_canvas);
        ReleaseMouseCapture();

        var width = Math.Abs(_current.X - _start.Value.X);
        var height = Math.Abs(_current.Y - _start.Value.Y);
        if (width < 6 || height < 6)
        {
            _start = null;
            _selection.Visibility = Visibility.Collapsed;
            return;
        }

        var p1 = PointToScreen(_start.Value);
        var p2 = PointToScreen(_current);
        var left = (int)Math.Round(Math.Min(p1.X, p2.X));
        var top = (int)Math.Round(Math.Min(p1.Y, p2.Y));
        var right = (int)Math.Round(Math.Max(p1.X, p2.X));
        var bottom = (int)Math.Round(Math.Max(p1.Y, p2.Y));
        SelectedRect = new ScreenRect(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
        Close();
    }

    private void UpdateSelectionVisual()
    {
        if (_start is null)
        {
            return;
        }

        var left = Math.Min(_start.Value.X, _current.X);
        var top = Math.Min(_start.Value.Y, _current.Y);
        Canvas.SetLeft(_selection, left);
        Canvas.SetTop(_selection, top);
        _selection.Width = Math.Abs(_current.X - _start.Value.X);
        _selection.Height = Math.Abs(_current.Y - _start.Value.Y);
        _selection.Visibility = Visibility.Visible;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SelectedRect = null;
            e.Handled = true;
            Close();
        }
    }
}
