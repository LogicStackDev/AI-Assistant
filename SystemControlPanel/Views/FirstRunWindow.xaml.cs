using System;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SystemControlPanel.Application.Ai;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Infrastructure.Ai;
using SystemControlPanel.Services;

namespace SystemControlPanel.Views;

/// <summary>Мастер первого запуска: объясняет принципы работы и проверяет API-ключ DeepSeek.</summary>
public partial class FirstRunWindow : Window
{
    private static readonly Brush NeutralStatusBrush = CreateBrush("#A9B5C6");
    private static readonly Brush SuccessStatusBrush = CreateBrush("#6FD69B");
    private static readonly Brush ErrorStatusBrush = CreateBrush("#F08A80");

    private readonly ISecretStore _secrets;
    private readonly IAiProvider _provider;
    private readonly DeepSeekEndpoint _endpoint;
    private readonly string _baseUrl;
    private bool _busy;

    public FirstRunWindow(ISecretStore secrets, IAiProvider provider, DeepSeekEndpoint endpoint, string baseUrl)
    {
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        _baseUrl = baseUrl;
        InitializeComponent();
        WindowTheme.EnableDarkTitleBar(this);
        Loaded += (_, _) => KeyBox.Focus();
    }

    private void OnLaterClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !_busy)
        {
            e.Handled = true;
            OnStartClick(sender, e);
        }
    }

    private async void OnStartClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var key = KeyBox.Password.Trim();
        StatusText.Text = string.Empty;
        if (key.Length == 0)
        {
            StatusText.Text = "Введите API-ключ DeepSeek. Если ключа пока нет, нажмите «Позже» и добавьте его в настройках.";
            return;
        }

        _busy = true;
        StartButton.IsEnabled = false;
        LaterButton.IsEnabled = false;
        StatusText.Foreground = NeutralStatusBrush;
        StatusText.Text = "Проверяю ключ и подключение к DeepSeek…";

        try
        {
            _secrets.SetApiKey(key);
            if (DeepSeekEndpoint.TryValidate(_baseUrl, out var url, out _))
            {
                _endpoint.BaseUrl = url;
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var models = await _provider.GetModelsAsync(cts.Token);
            StatusText.Foreground = SuccessStatusBrush;
            StatusText.Text = models.Count > 0
                ? "Ключ принят. Доступные модели: " + string.Join(", ", models)
                : "Ключ принят, сервис доступен.";
            DialogResult = true;
        }
        catch (OperationCanceledException)
        {
            StatusText.Foreground = ErrorStatusBrush;
            StatusText.Text = "Сервис не ответил вовремя. Проверьте подключение к интернету и повторите попытку или нажмите «Позже».";
        }
        catch (Exception ex)
        {
            StatusText.Foreground = ErrorStatusBrush;
            StatusText.Text = AiErrorFormatter.ToUserMessage(ex);
        }
        finally
        {
            _busy = false;
            StartButton.IsEnabled = true;
            LaterButton.IsEnabled = true;
        }
    }

    private static SolidColorBrush CreateBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
