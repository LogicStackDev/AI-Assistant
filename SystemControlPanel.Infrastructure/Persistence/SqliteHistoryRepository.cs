using System.Globalization;
using System.IO;
using System.Text;
using SystemControlPanel.Domain.Abstractions;
using SystemControlPanel.Domain.Models;
using Microsoft.Data.Sqlite;

namespace SystemControlPanel.Infrastructure.Persistence;

/// <summary>
/// Локальная история диалогов в SQLite. Заголовки, тексты сообщений, ошибки и миниатюры
/// шифруются DPAPI до записи в базу; метаданные (время, роли, токены) хранятся открыто.
/// </summary>
public sealed class SqliteHistoryRepository : IHistoryRepository
{
    private readonly string _connectionString;
    private readonly IDataProtector _protector;

    public SqliteHistoryRepository(string dbPath, IDataProtector protector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));

        var directory = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
        }.ToString();
    }

    /// <inheritdoc />
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (var wal = connection.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode=WAL;";
            await wal.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS Dialogs (
                Id TEXT PRIMARY KEY NOT NULL,
                Title BLOB NOT NULL,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS Messages (
                Id TEXT PRIMARY KEY NOT NULL,
                DialogId TEXT NOT NULL,
                Role TEXT NOT NULL,
                Text BLOB NOT NULL,
                CreatedAt TEXT NOT NULL,
                Status TEXT NOT NULL,
                Model TEXT NULL,
                PromptTokens INTEGER NULL,
                CompletionTokens INTEGER NULL,
                ReasoningTokens INTEGER NULL,
                TotalTokens INTEGER NULL,
                Error BLOB NULL,
                AttachmentWidth INTEGER NULL,
                AttachmentHeight INTEGER NULL,
                AttachmentSizeBytes INTEGER NULL,
                Thumbnail BLOB NULL,
                StartOffsetMs INTEGER NULL,
                DurationMs INTEGER NULL,
                FOREIGN KEY (DialogId) REFERENCES Dialogs(Id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS IX_Messages_DialogId ON Messages(DialogId);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DialogSummary>> GetDialogsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT d.Id, d.Title, d.CreatedAt, d.UpdatedAt,
                   (SELECT COUNT(*) FROM Messages m WHERE m.DialogId = d.Id)
            FROM Dialogs d
            ORDER BY d.UpdatedAt DESC;
            """;

        var result = new List<DialogSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new DialogSummary(
                Guid.Parse(reader.GetString(0)),
                DecryptText(reader.GetFieldValue<byte[]>(1)),
                ParseTimestamp(reader.GetString(2)),
                ParseTimestamp(reader.GetString(3)),
                reader.GetInt32(4)));
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<Dialog?> GetDialogAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);

        Dialog? dialog = null;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT Id, Title, CreatedAt, UpdatedAt FROM Dialogs WHERE Id = $id;";
            command.Parameters.AddWithValue("$id", id.ToString());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                dialog = new Dialog
                {
                    Id = Guid.Parse(reader.GetString(0)),
                    Title = DecryptText(reader.GetFieldValue<byte[]>(1)),
                    CreatedAt = ParseTimestamp(reader.GetString(2)),
                    UpdatedAt = ParseTimestamp(reader.GetString(3)),
                };
            }
        }

        if (dialog is null)
        {
            return null;
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT Id, Role, Text, CreatedAt, Status, Model,
                       PromptTokens, CompletionTokens, ReasoningTokens, TotalTokens,
                       Error, AttachmentWidth, AttachmentHeight, AttachmentSizeBytes, Thumbnail,
                       StartOffsetMs, DurationMs
                FROM Messages
                WHERE DialogId = $id
                ORDER BY CreatedAt, rowid;
                """;
            command.Parameters.AddWithValue("$id", id.ToString());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var message = new ChatMessage
                {
                    Id = Guid.Parse(reader.GetString(0)),
                    DialogId = id,
                    Role = Enum.Parse<MessageRole>(reader.GetString(1)),
                    Text = DecryptText(reader.GetFieldValue<byte[]>(2)),
                    CreatedAt = ParseTimestamp(reader.GetString(3)),
                    Status = Enum.Parse<MessageStatus>(reader.GetString(4)),
                    Model = reader.IsDBNull(5) ? null : reader.GetString(5),
                    Error = reader.IsDBNull(10) ? null : DecryptText(reader.GetFieldValue<byte[]>(10)),
                    StartOffsetMs = reader.IsDBNull(15) ? null : reader.GetInt64(15),
                    DurationMs = reader.IsDBNull(16) ? null : reader.GetInt32(16),
                };

                if (!reader.IsDBNull(6))
                {
                    message.Usage = new TokenUsage(
                        reader.GetInt32(6),
                        reader.GetInt32(7),
                        reader.IsDBNull(8) ? 0 : reader.GetInt32(8),
                        reader.IsDBNull(9) ? 0 : reader.GetInt32(9));
                }

                if (!reader.IsDBNull(11))
                {
                    byte[]? thumbnail = reader.IsDBNull(14) ? null : _protector.Unprotect(reader.GetFieldValue<byte[]>(14));
                    message.Attachment = new ScreenshotAttachment(
                        thumbnail,
                        reader.GetInt32(11),
                        reader.GetInt32(12),
                        reader.IsDBNull(13) ? 0 : reader.GetInt64(13));
                }

                dialog.Messages.Add(message);
            }
        }

        return dialog;
    }

    /// <inheritdoc />
    public async Task UpsertDialogAsync(Dialog dialog, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Dialogs (Id, Title, CreatedAt, UpdatedAt)
            VALUES ($id, $title, $created, $updated)
            ON CONFLICT(Id) DO UPDATE SET Title = excluded.Title, UpdatedAt = excluded.UpdatedAt;
            """;
        command.Parameters.AddWithValue("$id", dialog.Id.ToString());
        command.Parameters.AddWithValue("$title", _protector.Protect(Encoding.UTF8.GetBytes(dialog.Title)));
        command.Parameters.AddWithValue("$created", FormatTimestamp(dialog.CreatedAt));
        command.Parameters.AddWithValue("$updated", FormatTimestamp(dialog.UpdatedAt));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task AddMessageAsync(Guid dialogId, ChatMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Messages (Id, DialogId, Role, Text, CreatedAt, Status, Model,
                                  PromptTokens, CompletionTokens, ReasoningTokens, TotalTokens,
                                  Error, AttachmentWidth, AttachmentHeight, AttachmentSizeBytes, Thumbnail,
                                  StartOffsetMs, DurationMs)
            VALUES ($id, $dialogId, $role, $text, $created, $status, $model,
                    $prompt, $completion, $reasoning, $total,
                    $error, $aw, $ah, $asb, $thumb,
                    $startOffset, $duration);
            """;
        AddMessageParameters(command, dialogId, message);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await TouchDialogAsync(connection, dialogId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task UpdateMessageAsync(ChatMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE Messages SET
                Text = $text,
                Status = $status,
                Model = $model,
                PromptTokens = $prompt,
                CompletionTokens = $completion,
                ReasoningTokens = $reasoning,
                TotalTokens = $total,
                Error = $error
            WHERE Id = $id;
            """;
        command.Parameters.AddWithValue("$text", _protector.Protect(Encoding.UTF8.GetBytes(message.Text)));
        command.Parameters.AddWithValue("$status", message.Status.ToString());
        command.Parameters.AddWithValue("$model", (object?)message.Model ?? DBNull.Value);
        command.Parameters.AddWithValue("$prompt", message.Usage?.PromptTokens ?? 0);
        command.Parameters.AddWithValue("$completion", message.Usage?.CompletionTokens ?? 0);
        command.Parameters.AddWithValue("$reasoning", message.Usage?.ReasoningTokens ?? 0);
        command.Parameters.AddWithValue("$total", message.Usage?.Total ?? 0);
        command.Parameters.AddWithValue("$error", message.Error is null ? DBNull.Value : _protector.Protect(Encoding.UTF8.GetBytes(message.Error)));
        command.Parameters.AddWithValue("$id", message.Id.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await TouchDialogAsync(connection, message.DialogId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DeleteDialogAsync(Guid dialogId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM Dialogs WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", dialogId.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM Messages; DELETE FROM Dialogs;";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> PurgeOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM Dialogs WHERE UpdatedAt < $cutoff;";
        command.Parameters.AddWithValue("$cutoff", FormatTimestamp(cutoffUtc));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON;";
        await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private void AddMessageParameters(SqliteCommand command, Guid dialogId, ChatMessage message)
    {
        command.Parameters.AddWithValue("$id", message.Id.ToString());
        command.Parameters.AddWithValue("$dialogId", dialogId.ToString());
        command.Parameters.AddWithValue("$role", message.Role.ToString());
        command.Parameters.AddWithValue("$text", _protector.Protect(Encoding.UTF8.GetBytes(message.Text)));
        command.Parameters.AddWithValue("$created", FormatTimestamp(message.CreatedAt));
        command.Parameters.AddWithValue("$status", message.Status.ToString());
        command.Parameters.AddWithValue("$model", (object?)message.Model ?? DBNull.Value);

        var usage = message.Usage;
        command.Parameters.AddWithValue("$prompt", usage is null ? DBNull.Value : usage.PromptTokens);
        command.Parameters.AddWithValue("$completion", usage is null ? DBNull.Value : usage.CompletionTokens);
        command.Parameters.AddWithValue("$reasoning", usage is null ? DBNull.Value : usage.ReasoningTokens);
        command.Parameters.AddWithValue("$total", usage is null ? DBNull.Value : usage.Total);
        command.Parameters.AddWithValue("$error", message.Error is null ? DBNull.Value : _protector.Protect(Encoding.UTF8.GetBytes(message.Error)));

        var attachment = message.Attachment;
        command.Parameters.AddWithValue("$aw", attachment is null ? DBNull.Value : attachment.Width);
        command.Parameters.AddWithValue("$ah", attachment is null ? DBNull.Value : attachment.Height);
        command.Parameters.AddWithValue("$asb", attachment is null ? DBNull.Value : attachment.SizeBytes);
        command.Parameters.AddWithValue("$thumb", attachment?.ThumbnailPng is null ? DBNull.Value : _protector.Protect(attachment.ThumbnailPng));
        command.Parameters.AddWithValue("$startOffset", message.StartOffsetMs is null ? DBNull.Value : message.StartOffsetMs.Value);
        command.Parameters.AddWithValue("$duration", message.DurationMs is null ? DBNull.Value : message.DurationMs.Value);
    }

    private static async Task TouchDialogAsync(SqliteConnection connection, Guid dialogId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Dialogs SET UpdatedAt = $updated WHERE Id = $id;";
        command.Parameters.AddWithValue("$updated", FormatTimestamp(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("$id", dialogId.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private string DecryptText(byte[] encrypted)
    {
        return Encoding.UTF8.GetString(_protector.Unprotect(encrypted));
    }

    private static string FormatTimestamp(DateTimeOffset value)
    {
        return value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    }

    private static DateTimeOffset ParseTimestamp(string value)
    {
        return DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    }
}
