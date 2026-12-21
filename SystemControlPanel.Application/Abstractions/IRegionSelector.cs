using SystemControlPanel.Domain.Models;

namespace SystemControlPanel.Application.Abstractions;

/// <summary>Интерактивный выбор прямоугольной области на экране (реализуется в UI-слое).</summary>
public interface IRegionSelector
{
    /// <summary>Показывает оверлей выделения. Возвращает null, если пользователь отменил выбор (Esc).</summary>
    Task<ScreenRect?> SelectRegionAsync(CancellationToken cancellationToken = default);
}
