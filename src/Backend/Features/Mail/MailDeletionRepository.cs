using System.Text.Json;
using Microsoft.EntityFrameworkCore;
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
        await using var db = _db.CreateContext();
        var row = new MailDeletionRequestRow
        {
            UserId = _user.UserId,
            ItemsJson = JsonSerializer.Serialize(items, JsonOpts),
            Reason = reason,
            Status = "pending",
            CreatedAt = now,
        };
        db.MailDeletionRequests.Add(row);
        await db.SaveChangesAsync(ct);
        return new MailDeletionRequest(row.Id, items, reason, false, now);
    }

    public async Task<MailDeletionRequest?> GetAsync(long id, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var r = await db.MailDeletionRequests.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct);
        if (r is null) return null;
        return new MailDeletionRequest(
            r.Id,
            JsonSerializer.Deserialize<List<MailDeletionItem>>(r.ItemsJson, JsonOpts) ?? [],
            r.Reason,
            r.Status == "executed",
            r.CreatedAt);
    }

    public async Task MarkExecutedAsync(long id, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        await db.MailDeletionRequests.Where(x => x.Id == id && x.UserId == userId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, "executed")
                .SetProperty(x => x.ExecutedAt, (DateTimeOffset?)now), ct);
    }

    /// <summary>Zeitpunkt der jüngsten Chat-Nachricht des Users — Grundlage der Lösch-Freigabe.</summary>
    public async Task<DateTimeOffset?> GetLatestUserMessageAtAsync(CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var row = await db.Messages.AsNoTracking()
            .Where(m => m.UserId == userId && m.Role == "user")
            .OrderByDescending(m => m.Id)
            .FirstOrDefaultAsync(ct);
        return row?.CreatedAt;
    }

    public async Task LogTrashedAsync(
        long accountId, MailMoveResult moved, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        db.MailTrashLog.Add(new MailTrashLogRow
        {
            UserId = _user.UserId,
            AccountId = accountId,
            MessageId = moved.MessageId,
            Subject = moved.Subject,
            FromAddress = moved.FromAddress,
            OriginalFolder = moved.SourceFolder,
            TrashedAt = now,
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Jüngster, noch nicht wiederhergestellter Papierkorb-Eintrag zu einer Message-ID.</summary>
    public async Task<MailTrashEntry?> FindTrashedAsync(long accountId, string? messageId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(messageId)) return null;
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var r = await db.MailTrashLog.AsNoTracking()
            .Where(x => x.UserId == userId && x.AccountId == accountId && x.MessageId == messageId && x.RestoredAt == null)
            .OrderByDescending(x => x.Id)
            .FirstOrDefaultAsync(ct);
        return r is null ? null : new MailTrashEntry(r.Id, r.AccountId, r.MessageId, r.OriginalFolder);
    }

    public async Task MarkRestoredAsync(long trashEntryId, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        await db.MailTrashLog.Where(x => x.Id == trashEntryId && x.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RestoredAt, (DateTimeOffset?)now), ct);
    }
}
