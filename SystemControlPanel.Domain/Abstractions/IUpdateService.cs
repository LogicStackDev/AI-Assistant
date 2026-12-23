using SystemControlPanel.Domain.Models;

namespace SystemControlPanel.Domain.Abstractions;

/// <summary>Проверка, загрузка и запуск установки обновления приложения.</summary>
public interface IUpdateService
{
    /// <summary>Возвращает более новый стабильный релиз или null, если установлена последняя версия.</summary>
    Task<AppReleaseInfo?> CheckForUpdateAsync(CancellationToken cancellationToken = default);

    /// <summary>Скачивает exe, проверяет SHA-256 и возвращает путь к готовому файлу.</summary>
    Task<string> DownloadUpdateAsync(
        AppReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Запускает загруженный exe в режиме установки после завершения текущего процесса.</summary>
    void BeginInstall(string downloadedExePath);
}
