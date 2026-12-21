using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Settings;

namespace SystemControlPanel.Infrastructure.Persistence;

/// <summary>Хранит настройки в JSON в %LOCALAPPDATA%. Секреты в файл не попадают.</summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly Serilog.ILogger Log = Serilog.Log.ForContext<JsonSettingsStore>();

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public JsonSettingsStore(string? settingsFilePath = null)
    {
        SettingsFilePath = string.IsNullOrWhiteSpace(settingsFilePath) ? AppPaths.SettingsFile : settingsFilePath;
    }

    /// <inheritdoc />
    public string SettingsFilePath { get; }

    /// <inheritdoc />
    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(SettingsFilePath))
            {
                return new AppSettings();
            }

            try
            {
                var json = await File.ReadAllTextAsync(SettingsFilePath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions) ?? new AppSettings();
                settings.Normalize();
                return settings;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                Log.Warning(ex, "Файл настроек повреждён или недоступен; используются значения по умолчанию");
                return new AppSettings();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            settings.Normalize();
            var directory = Path.GetDirectoryName(SettingsFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(settings, SerializerOptions);
            var tempFile = SettingsFilePath + ".tmp";
            await File.WriteAllTextAsync(tempFile, json, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            File.Move(tempFile, SettingsFilePath, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }
}
