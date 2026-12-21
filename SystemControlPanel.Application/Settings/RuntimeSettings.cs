using SystemControlPanel.Domain.Settings;

namespace SystemControlPanel.Application.Settings;

/// <summary>
/// Текущие настройки, общие для всех компонентов приложения. Экземпляр класса создаётся один раз;
/// при сохранении из окна параметров содержимое заменяется целиком через <see cref="Replace"/>.
/// </summary>
public sealed class RuntimeSettings
{
    public RuntimeSettings(AppSettings initial)
    {
        Current = initial ?? throw new ArgumentNullException(nameof(initial));
    }

    public AppSettings Current { get; private set; }

    public void Replace(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Normalize();
        Current = settings;
    }
}
