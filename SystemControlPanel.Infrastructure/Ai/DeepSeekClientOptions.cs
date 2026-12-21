namespace SystemControlPanel.Infrastructure.Ai;

/// <summary>Таймауты и параметры повторов обращений к DeepSeek API.</summary>
public sealed class DeepSeekClientOptions
{
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan AsrTimeout { get; init; } = TimeSpan.FromSeconds(180);
    public TimeSpan ErrorBodyTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public int MaxAttempts { get; init; } = 3;
    public TimeSpan BaseRetryDelay { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(20);
}
