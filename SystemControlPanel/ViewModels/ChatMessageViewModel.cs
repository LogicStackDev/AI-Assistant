using System;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using SystemControlPanel.Domain.Models;

namespace SystemControlPanel.ViewModels;

/// <summary>Представление одного сообщения в ленте. Обёртка над доменной моделью <see cref="ChatMessage"/>.</summary>
public sealed class ChatMessageViewModel : ObservableObject
{
    public ChatMessageViewModel(ChatMessage message, BitmapImage? thumbnailOverride = null)
    {
        Message = message ?? throw new ArgumentNullException(nameof(message));
        Thumbnail = thumbnailOverride ?? TryDecodePng(message.Attachment?.ThumbnailPng);
    }

    public ChatMessage Message { get; }

    public Guid Id => Message.Id;

    public MessageRole Role => Message.Role;

    public BitmapImage? Thumbnail { get; }

    public Visibility UserVisibility => Role == MessageRole.User ? Visibility.Visible : Visibility.Collapsed;

    public Visibility AssistantVisibility => Role == MessageRole.Assistant ? Visibility.Visible : Visibility.Collapsed;

    public Visibility TranscriptVisibility => Role == MessageRole.Transcript ? Visibility.Visible : Visibility.Collapsed;

    public Visibility SystemVisibility => Role == MessageRole.System ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ThumbnailVisibility => Thumbnail is null ? Visibility.Collapsed : Visibility.Visible;

    public string DisplayText
    {
        get
        {
            if (Role != MessageRole.Assistant)
            {
                return Message.Text;
            }

            if (!string.IsNullOrEmpty(Message.Text))
            {
                return Message.Text;
            }

            return Message.Status switch
            {
                MessageStatus.Streaming => "…",
                MessageStatus.Cancelled => "Генерация остановлена.",
                MessageStatus.Error => string.Empty,
                _ => string.Empty,
            };
        }
    }

    public string TranscriptHeader
    {
        get
        {
            var offset = TimeSpan.FromMilliseconds(Math.Max(0, Message.StartOffsetMs ?? 0));
            var stamp = offset.TotalHours >= 1 ? offset.ToString(@"h\:mm\:ss") : offset.ToString(@"mm\:ss");
            return "Распознанная речь · " + stamp;
        }
    }

    public string UsageText
    {
        get
        {
            if (Role != MessageRole.Assistant || Message.Usage is not { } usage)
            {
                return string.Empty;
            }

            var text = $"Токены: {usage.PromptTokens} → {usage.CompletionTokens}";
            if (usage.ReasoningTokens > 0)
            {
                text += $" (размышления: {usage.ReasoningTokens})";
            }

            return text + $" · всего {usage.Total}";
        }
    }

    public Visibility UsageVisibility => string.IsNullOrEmpty(UsageText) ? Visibility.Collapsed : Visibility.Visible;

    public string ErrorMessage => Message.Error ?? string.Empty;

    public Visibility ErrorVisibility => string.IsNullOrEmpty(ErrorMessage) ? Visibility.Collapsed : Visibility.Visible;

    public Visibility CopyVisibility =>
        Role == MessageRole.Assistant && !string.IsNullOrWhiteSpace(Message.Text) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Уведомляет представление об изменении текста, статуса или статистики сообщения.</summary>
    public void Refresh()
    {
        OnPropertyChanged(string.Empty);
    }

    private static BitmapImage? TryDecodePng(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
