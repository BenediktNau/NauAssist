using System.Text.Json;
using Dapper;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Mail;

/// <summary>Eine zum Löschen vorgeschlagene Mail.</summary>
public sealed record MailDeletionItem(long AccountId, string Folder, uint Uid, string Subject, string From);

public sealed record MailDeletionRequest(
    long Id,
    IReadOnlyList<MailDeletionItem> Items,
    string Reason,
    bool Executed,
    DateTimeOffset CreatedAt);

public sealed record MailTrashEntry(long Id, long AccountId, string? MessageId, string OriginalFolder);

/// <summary>Lösch-Anträge und Papierkorb-Protokoll — immer user-getrennt.</summary>
public sealed class MailDeletionRepository
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly AppDb _db;
    private readonly IUserContext _user;

    public MailDeletionRepository(AppDb db, IUserContext user)
    {
        _db = db;
        _user = user;
    }

    public async Task<MailDeletionRequest> CreateAsync(
        IReadOnlyList<MailDeletionItem> items, string reason, DateTimeOffset now, CancellationToken ct)
    {
        using var conn = _db.OpenConnection();
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            """
            INSERT INTO mail_deletion_requests(user_id, items_json, reason, status, created_at)
            VALUES(@userId, @itemsJson, @reason, 'pending', @now);
            SELECT last_insert_rowid();
            """,
            new { userId = _user.UserId, itemsJson = JsonSerializer.Serialize(items, JsonOpts), reason, now = now.ToString("O") },
            cancellationToken: ct));
        return new MailDeletionRequest(id, items, reason, false, now);
    }

    public async Task<MailDeletionRequest?> GetAsync(long id, CancellationToken ct)
    {
        using var conn = _db.OpenConnection();
        var row = await conn.QuerySingleOrDefaultAsync<(long id, string items_json, string reason, string status, string created_at)?>(
            new CommandDefinition(
                "SELECT id, items_json, reason, status, created_at FROM mail_deletion_requests WHERE id = @id AND user_id = @userId;",
                new { id, userId = _user.UserId },
                cancellationToken: ct));
        if (row is null) return null;
        var r = row.Value;
        return new MailDeletionRequest(
            r.id,
            JsonSerializer.Deserialize<List<MailDeletionItem>>(r.items_json, JsonOpts) ?? [],
            r.reason,
            r.status == "executed",
            DateTimeOffset.Parse(r.created_at));
    }

    public async Task MarkExecutedAsync(long id, DateTimeOffset now, CancellationToken ct)
    {
        using var conn = _db.OpenConnection();
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE mail_deletion_requests SET status = 'executed', executed_at = @now WHERE id = @id AND user_id = @userId;",
            new { id, userId = _user.UserId, now = now.ToString("O") },
            cancellationToken: ct));
    }

    /// <summary>Zeitpunkt der jüngsten Chat-Nachricht des Users — Grundlage der Lösch-Freigabe.</summary>
    public async Task<DateTimeOffset?> GetLatestUserMessageAtAsync(CancellationToken ct)
    {
        using var conn = _db.OpenConnection();
        var raw = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT created_at FROM messages WHERE user_id = @userId AND role = 'user' ORDER BY id DESC LIMIT 1;",
            new { userId = _user.UserId },
            cancellationToken: ct));
        return raw is null ? null : DateTimeOffset.Parse(raw);
    }

    public async Task LogTrashedAsync(
        long accountId, MailMoveResult moved, DateTimeOffset now, CancellationToken ct)
    {
        using var conn = _db.OpenConnection();
        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO mail_trash_log(user_id, account_id, message_id, subject, from_address, original_folder, trashed_at)
            VALUES(@userId, @accountId, @messageId, @subject, @from, @originalFolder, @now);
            """,
            new
            {
                userId = _user.UserId,
                accountId,
                messageId = moved.MessageId,
                subject = moved.Subject,
                from = moved.FromAddress,
                originalFolder = moved.SourceFolder,
                now = now.ToString("O"),
            },
            cancellationToken: ct));
    }

    /// <summary>Jüngster, noch nicht wiederhergestellter Papierkorb-Eintrag zu einer Message-ID.</summary>
    public async Task<MailTrashEntry?> FindTrashedAsync(long accountId, string? messageId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(messageId)) return null;
        using var conn = _db.OpenConnection();
        var row = await conn.QuerySingleOrDefaultAsync<(long id, long account_id, string? message_id, string original_folder)?>(
            new CommandDefinition(
                """
                SELECT id, account_id, message_id, original_folder FROM mail_trash_log
                WHERE user_id = @userId AND account_id = @accountId AND message_id = @messageId AND restored_at IS NULL
                ORDER BY id DESC LIMIT 1;
                """,
                new { userId = _user.UserId, accountId, messageId },
                cancellationToken: ct));
        return row is null ? null : new MailTrashEntry(row.Value.id, row.Value.account_id, row.Value.message_id, row.Value.original_folder);
    }

    public async Task MarkRestoredAsync(long trashEntryId, DateTimeOffset now, CancellationToken ct)
    {
        using var conn = _db.OpenConnection();
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE mail_trash_log SET restored_at = @now WHERE id = @id AND user_id = @userId;",
            new { id = trashEntryId, userId = _user.UserId, now = now.ToString("O") },
            cancellationToken: ct));
    }
}
