using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Models;
using SystemControlPanel.Infrastructure.Persistence;

namespace SystemControlPanel.Infrastructure.Updates;

/// <summary>
/// Проверяет последний стабильный GitHub Release, скачивает SystemControlPanel.exe и SHA256SUMS.txt,
/// сверяет SHA-256 и запускает загруженный exe как установщик обновления.
/// </summary>
public sealed class GitHubUpdateService : IUpdateService
{
    public const string ExeAssetName = "SystemControlPanel.exe";
    public const string ChecksumAssetName = "SHA256SUMS.txt";
    private const string RepositoryUrl = "https://github.com/LogicStackDev/AI-Assistant";
    private static readonly Uri LatestReleaseUri = new(RepositoryUrl + "/releases/latest");
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ChecksumTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(15);

    private readonly HttpClient _http;
    private readonly Version _currentVersion;
    private readonly string _updatesDirectory;
    private readonly Func<string?> _processPathAccessor;

    public GitHubUpdateService(
        HttpClient? http = null,
        Version? currentVersion = null,
        string? updatesDirectory = null,
        Func<string?>? processPathAccessor = null)
    {
        _http = http ?? CreateHttpClient();
        _currentVersion = currentVersion
                          ?? typeof(GitHubUpdateService).Assembly.GetName().Version
                          ?? new Version(0, 0);
        _updatesDirectory = string.IsNullOrWhiteSpace(updatesDirectory)
            ? Path.Combine(AppPaths.Root, "updates")
            : updatesDirectory;
        _processPathAccessor = processPathAccessor ?? (() => Environment.ProcessPath);
    }

    public async Task<AppReleaseInfo?> CheckForUpdateAsync(CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CreateLinkedTimeout(cancellationToken, CheckTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUri);
        request.Headers.UserAgent.ParseAdd("SystemControlPanel-Updater");

        using var response = await _http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            timeoutCts.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var finalUri = response.RequestMessage?.RequestUri
                       ?? throw new InvalidDataException("GitHub не сообщил адрес последнего релиза.");
        var segments = finalUri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var tagIndex = Array.FindIndex(segments, part => string.Equals(part, "tag", StringComparison.OrdinalIgnoreCase));
        if (tagIndex < 0 || tagIndex + 1 >= segments.Length)
        {
            throw new InvalidDataException($"Не удалось определить тег последнего релиза из адреса {finalUri}.");
        }

        var tagName = Uri.UnescapeDataString(segments[tagIndex + 1]);
        if (!TryParseTagVersion(tagName, out var releaseVersion))
        {
            throw new InvalidDataException($"Не удалось разобрать версию из тега GitHub: {tagName}.");
        }

        if (CompareVersions(releaseVersion, _currentVersion) <= 0)
        {
            return null;
        }

        var escapedTag = Uri.EscapeDataString(tagName);
        var downloadBase = $"{RepositoryUrl}/releases/download/{escapedTag}";
        var exeUri = new Uri($"{downloadBase}/{ExeAssetName}");
        var checksumUri = new Uri($"{downloadBase}/{ChecksumAssetName}");
        var releaseUrl = $"{RepositoryUrl}/releases/tag/{escapedTag}";

        return new AppReleaseInfo(
            releaseVersion,
            tagName,
            "SystemControlPanel " + tagName,
            releaseUrl,
            exeUri,
            checksumUri);
    }

    public async Task<string> DownloadUpdateAsync(
        AppReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);

        string checksumText;
        using (var checksumCts = CreateLinkedTimeout(cancellationToken, ChecksumTimeout))
        using (var checksumResponse = await _http.GetAsync(
                   release.ChecksumDownloadUri,
                   HttpCompletionOption.ResponseContentRead,
                   checksumCts.Token).ConfigureAwait(false))
        {
            checksumResponse.EnsureSuccessStatusCode();
            checksumText = await checksumResponse.Content.ReadAsStringAsync(checksumCts.Token).ConfigureAwait(false);
        }

        var expectedHashHex = ParseChecksum(checksumText, ExeAssetName);
        var expectedHash = Convert.FromHexString(expectedHashHex);

        var versionDirectory = Path.Combine(_updatesDirectory, "v" + FormatVersion(release.Version));
        Directory.CreateDirectory(versionDirectory);
        var finalPath = Path.Combine(versionDirectory, ExeAssetName);
        var temporaryPath = finalPath + ".download";

        using var downloadCts = CreateLinkedTimeout(cancellationToken, DownloadTimeout);
        try
        {
            using var response = await _http.GetAsync(
                release.ExeDownloadUri,
                HttpCompletionOption.ResponseHeadersRead,
                downloadCts.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength;
            await using var input = await response.Content.ReadAsStreamAsync(downloadCts.Token).ConfigureAwait(false);
            await using (var output = new FileStream(
                             temporaryPath,
                             FileMode.Create,
                             FileAccess.Write,
                             FileShare.None,
                             bufferSize: 81920,
                             useAsync: true))
            {
                var buffer = new byte[81920];
                long downloaded = 0;
                progress?.Report(0);
                while (true)
                {
                    var read = await input.ReadAsync(buffer, downloadCts.Token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), downloadCts.Token).ConfigureAwait(false);
                    downloaded += read;
                    if (totalBytes is > 0)
                    {
                        progress?.Report(Math.Min(100.0, downloaded * 100.0 / totalBytes.Value));
                    }
                }

                await output.FlushAsync(downloadCts.Token).ConfigureAwait(false);
            }

            byte[] actualHash;
            using (var sha256 = SHA256.Create())
            await using (var verificationStream = new FileStream(
                             temporaryPath,
                             FileMode.Open,
                             FileAccess.Read,
                             FileShare.Read,
                             bufferSize: 81920,
                             useAsync: true))
            {
                actualHash = await sha256.ComputeHashAsync(verificationStream, downloadCts.Token).ConfigureAwait(false);
            }

            if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
            {
                throw new InvalidDataException(
                    "SHA-256 скачанного файла не совпал с SHA256SUMS.txt. Обновление отменено.");
            }

            File.Move(temporaryPath, finalPath, overwrite: true);
            progress?.Report(100);
            return finalPath;
        }
        catch
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch
            {
                // Исходная ошибка важнее ошибки очистки временного файла.
            }

            throw;
        }
    }

    public void BeginInstall(string downloadedExePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadedExePath);
        var downloadedFullPath = Path.GetFullPath(downloadedExePath);
        if (!File.Exists(downloadedFullPath))
        {
            throw new FileNotFoundException("Загруженный файл обновления не найден.", downloadedFullPath);
        }

        var targetPath = _processPathAccessor();
        if (string.IsNullOrWhiteSpace(targetPath) || !File.Exists(targetPath))
        {
            throw new InvalidOperationException("Не удалось определить путь к текущему SystemControlPanel.exe.");
        }

        targetPath = Path.GetFullPath(targetPath);
        if (!string.Equals(Path.GetFileName(targetPath), ExeAssetName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Автообновление поддерживается только для опубликованного SystemControlPanel.exe.");
        }

        if (string.Equals(targetPath, downloadedFullPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Загруженный файл совпадает с текущим приложением.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = downloadedFullPath,
            WorkingDirectory = Path.GetDirectoryName(downloadedFullPath) ?? _updatesDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(UpdateInstaller.ApplyArgument);
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add(targetPath);

        using var installer = Process.Start(startInfo)
                              ?? throw new InvalidOperationException("Не удалось запустить установщик обновления.");
    }

    public static bool TryParseTagVersion(string? tagName, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(tagName))
        {
            return false;
        }

        var value = tagName.Trim();
        if (value.StartsWith('v') || value.StartsWith('V'))
        {
            value = value[1..];
        }

        if (Version.TryParse(value, out var parsed) && parsed.Major >= 0 && parsed.Minor >= 0)
        {
            version = parsed;
            return true;
        }

        return false;
    }

    public static string FormatVersion(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return version.Build >= 0
            ? version.ToString(3)
            : version.ToString();
    }

    private static int CompareVersions(Version left, Version right)
    {
        return (left.Major, left.Minor, Math.Max(0, left.Build), Math.Max(0, left.Revision))
            .CompareTo((right.Major, right.Minor, Math.Max(0, right.Build), Math.Max(0, right.Revision)));
    }

    private static string ParseChecksum(string checksumText, string fileName)
    {
        foreach (var rawLine in checksumText.Split('\n'))
        {
            var parts = rawLine.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                continue;
            }

            var hash = parts[0];
            var listedName = parts[1].TrimStart('*');
            if (!string.Equals(listedName, fileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (hash.Length == 64 && hash.All(Uri.IsHexDigit))
            {
                return hash.ToUpperInvariant();
            }
        }

        throw new InvalidDataException($"В {ChecksumAssetName} не найдена корректная сумма SHA-256 для {fileName}.");
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        return new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private static CancellationTokenSource CreateLinkedTimeout(CancellationToken cancellationToken, TimeSpan timeout)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        return cts;
    }
}
