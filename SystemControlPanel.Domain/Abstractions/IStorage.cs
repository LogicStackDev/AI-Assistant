using SystemControlPanel.Domain.Models;
using SystemControlPanel.Domain.Settings;

namespace SystemControlPanel.Domain.Abstractions;

/// <summary>Хранение настроек в JSON без секретов.</summary>
public interface ISettingsStore
{
    string SettingsFilePath { get; }
    Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);
}

/// <summary>Хранилище API-ключа (реализация — Windows Credential Manager).</summary>
public interface ISecretStore
{
    string? GetApiKey();
    void SetApiKey(string apiKey);
    void DeleteApiKey();
}

/// <summary>Шифрование чувствительных полей истории (реализация — DPAPI, текущий пользователь).</summary>
public interface IDataProtector
{
    byte[] Protect(byte[] plainBytes);
    byte[] Unprotect(byte[] protectedBytes);
}

/// <summary>Локальная история диалогов в SQLite. Тексты шифруются до записи.</summary>
public interface IHistoryRepository
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DialogSummary>> GetDialogsAsync(CancellationToken cancellationToken = default);
    Task<Dialog?> GetDialogAsync(Guid id, CancellationToken cancellationToken = default);
    Task UpsertDialogAsync(Dialog dialog, CancellationToken cancellationToken = default);
    Task AddMessageAsync(Guid dialogId, ChatMessage message, CancellationToken cancellationToken = default);
    Task UpdateMessageAsync(ChatMessage message, CancellationToken cancellationToken = default);
    Task DeleteDialogAsync(Guid dialogId, CancellationToken cancellationToken = default);
    Task ClearAsync(CancellationToken cancellationToken = default);

    /// <summary>Удаляет диалоги, не обновлявшиеся после указанного момента. Возвращает число удалённых диалогов.</summary>
    Task<int> PurgeOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default);
}
