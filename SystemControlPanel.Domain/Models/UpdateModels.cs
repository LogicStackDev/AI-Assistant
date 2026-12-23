namespace SystemControlPanel.Domain.Models;

/// <summary>Сведения о более новом GitHub Release, пригодном для обновления приложения.</summary>
public sealed record AppReleaseInfo(
    Version Version,
    string TagName,
    string Title,
    string ReleaseUrl,
    Uri ExeDownloadUri,
    Uri ChecksumDownloadUri);
