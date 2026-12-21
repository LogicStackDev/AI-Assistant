using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SystemControlPanel.Services;

/// <summary>
/// Обычная иконка в области уведомлений Windows с контекстным меню. Не скрывает процесс
/// и не влияет на отображение окна при демонстрации экрана. Может быть отключена в настройках.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _idleIcon;
    private readonly Icon _listeningIcon;
    private readonly ContextMenuStrip _menu;
    private bool _listening;
    private bool _disposed;

    public TrayIconService()
    {
        _idleIcon = CreateIcon(active: false);
        _listeningIcon = CreateIcon(active: true);
        _menu = new ContextMenuStrip();

        var toggleItem = new ToolStripMenuItem("Показать / Скрыть");
        toggleItem.Click += (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty);
        var settingsItem = new ToolStripMenuItem("Настройки");
        settingsItem.Click += (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty);
        var exitItem = new ToolStripMenuItem("Выход");
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        _menu.Items.Add(toggleItem);
        _menu.Items.Add(settingsItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _idleIcon,
            Text = "ИИ-ассистент рабочего стола — ожидание",
            ContextMenuStrip = _menu,
            Visible = false,
        };
        _notifyIcon.DoubleClick += (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? ShowRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler? ExitRequested;

    public void SetVisible(bool visible)
    {
        if (!_disposed)
        {
            _notifyIcon.Visible = visible;
        }
    }

    public void SetListening(bool listening)
    {
        if (_disposed || _listening == listening)
        {
            return;
        }

        _listening = listening;
        _notifyIcon.Icon = listening ? _listeningIcon : _idleIcon;
        _notifyIcon.Text = listening ? "ИИ-ассистент — идёт прослушивание" : "ИИ-ассистент рабочего стола — ожидание";
    }

    public void ShowBalloon(string title, string text)
    {
        if (!_disposed && _notifyIcon.Visible)
        {
            _notifyIcon.ShowBalloonTip(3000, title, text, ToolTipIcon.Info);
        }
    }

    private static Icon CreateIcon(bool active)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.Transparent);
            using var background = new SolidBrush(Color.FromArgb(31, 56, 100));
            graphics.FillEllipse(background, 1, 1, 30, 30);
            using var font = new Font("Segoe UI", 17, FontStyle.Bold, GraphicsUnit.Pixel);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            graphics.DrawString("И", font, Brushes.White, new RectangleF(0, 0, 32, 31), format);
            if (active)
            {
                using var accent = new SolidBrush(Color.FromArgb(76, 217, 130));
                graphics.FillEllipse(accent, 21, 21, 10, 10);
                using var pen = new Pen(Color.White, 1.5f);
                graphics.DrawEllipse(pen, 21, 21, 10, 10);
            }
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var temporary = Icon.FromHandle(handle);
            return (Icon)temporary.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _idleIcon.Dispose();
        _listeningIcon.Dispose();
    }
}
