using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace SystemControlPanel.Infrastructure.Updates;

/// <summary>Результат работы вспомогательного режима установки обновления.</summary>
public sealed record UpdateInstallResult(bool Success, string ErrorMessage = "");

/// <summary>
/// Установка уже скачанного и проверенного exe. Запущенный с <see cref="ApplyArgument"/> новый exe
/// ждёт завершения старого процесса, подменяет целевой SystemControlPanel.exe и запускает его.
/// </summary>
public static class UpdateInstaller
{
    public const string ApplyArgument = "--apply-update";
    private const int MaxAttempts = 40;

    public static bool IsApplyInvocation(IReadOnlyList<string> args)
    {
        return args.Count > 0 && string.Equals(args[0], ApplyArgument, StringComparison.Ordinal);
    }

    public static async Task<UpdateInstallResult> RunAsync(
        IReadOnlyList<string> args,
        CancellationToken cancellationToken = default)
    {
        if (args.Count < 3
            || !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var oldProcessId))
        {
            return new UpdateInstallResult(false, "Некорректные параметры установки обновления.");
        }

        var downloadedExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(downloadedExe) || !File.Exists(downloadedExe))
        {
            return new UpdateInstallResult(false, "Не удалось определить путь к загруженному файлу обновления.");
        }

        var downloadedFullPath = downloadedExe;
        string targetExe;
        try
        {
            targetExe = Path.GetFullPath(args[2]);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new UpdateInstallResult(false, "Некорректный путь к приложению.");
        }

        if (!string.Equals(Path.GetFileName(targetExe), "SystemControlPanel.exe", StringComparison.OrdinalIgnoreCase))
        {
            return new UpdateInstallResult(false, "Обновлять можно только SystemControlPanel.exe.");
        }

        if (string.Equals(Path.GetFullPath(downloadedFullPath), targetExe, StringComparison.OrdinalIgnoreCase))
        {
            return new UpdateInstallResult(false, "Загруженный файл совпадает с текущим приложением.");
        }

        if (!File.Exists(targetExe))
        {
            return new UpdateInstallResult(false, "Текущий SystemControlPanel.exe не найден.");
        }

        if (!await WaitForOldProcessAsync(oldProcessId, cancellationToken).ConfigureAwait(false))
        {
            return new UpdateInstallResult(false, "Старое приложение не завершилось за отведённое время.");
        }

        Exception? lastError = null;
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                ReplaceAndStart(downloadedFullPath, targetExe);
                return new UpdateInstallResult(true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lastError = ex;
            }

            if (attempt < MaxAttempts)
            {
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }
        }

        return new UpdateInstallResult(
            false,
            "Не удалось заменить SystemControlPanel.exe: " + (lastError?.Message ?? "файл занят другим процессом."));
    }

    private static async Task<bool> WaitForOldProcessAsync(int processId, CancellationToken cancellationToken)
    {
        if (processId <= 0)
        {
            return true;
        }

        try
        {
            using var oldProcess = Process.GetProcessById(processId);
            if (!string.Equals(oldProcess.ProcessName, "SystemControlPanel", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));
            await oldProcess.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return true;
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private static void ReplaceAndStart(string downloadedExe, string targetExe)
    {
        var backupExe = targetExe + ".old";
        var targetDirectory = Path.GetDirectoryName(targetExe)
                              ?? throw new InvalidOperationException("Не удалось определить папку приложения.");

        File.Move(targetExe, backupExe, overwrite: true);
        try
        {
            File.Copy(downloadedExe, targetExe, overwrite: false);
            using var started = Process.Start(new ProcessStartInfo
            {
                FileName = targetExe,
                WorkingDirectory = targetDirectory,
                UseShellExecute = true,
            }) ?? throw new InvalidOperationException("Windows не запустила новый SystemControlPanel.exe.");
        }
        catch
        {
            try
            {
                if (File.Exists(targetExe))
                {
                    File.Delete(targetExe);
                }
            }
            catch
            {
                // Ниже всё равно пробуем вернуть исходный файл.
            }

            try
            {
                if (File.Exists(backupExe))
                {
                    File.Move(backupExe, targetExe, overwrite: true);
                }
            }
            catch
            {
                // Ошибка замены будет возвращена вызывающему коду.
            }

            throw;
        }

        try
        {
            File.Delete(backupExe);
        }
        catch
        {
            // Резервная копия не нужна после успешного запуска новой версии.
        }
    }
}
