using System.IO;

namespace SystemControlPanel.Infrastructure.Persistence;

/// <summary>Локальные пути приложения в профиле текущего пользователя.</summary>
public static class AppPaths
{
    public const string ProductFolderName = "SystemControlPanel";

    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ProductFolderName);

    public static string SettingsFile => Path.Combine(Root, "settings.json");

    public static string HistoryDatabaseFile => Path.Combine(Root, "history.db");

    public static string LogsDirectory => Path.Combine(Root, "logs");
}
