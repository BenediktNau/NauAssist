using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Mail.Client;

public static class MailDraftModes
{
    public const string New = "new";
    public const string Reply = "reply";
    public const string Forward = "forward";
}

public static class MailDraftStatus
{
    public const string Draft = "draft";
    public const string Scheduled = "scheduled";
    public const string Sending = "sending";
    public const string Failed = "failed";
}

public sealed record MailDraftAttachment(string FileName, string? ContentType, string Base64);

/// <summary>
/// Inhalt eines Entwurfs. <c>Ref*</c> zeigt auf die beantwortete bzw. weitergeleitete Mail,
/// <c>Origin*</c> auf einen Entwurf vom Server, der hier weitergeschrieben wird.
/// </summary>
public sealed record MailDraftContent(
    long AccountId,
    string To,
    string Cc,
    string Bcc,
    string Subject,
    string BodyHtml,
    string Mode,
    string? RefFolder = null,
    uint? RefUid = null,
    string? RefMessageId = null,
    IReadOnlyList<string>? RefReferences = null,
    bool ForwardAttachments = false,
    string? OriginFolder = null,
    uint? OriginUid = null,
    IReadOnlyList<MailDraftAttachment>? Attachments = null);

public sealed record MailDraft(
    long Id,
    string Status,
    MailDraftContent Content,
    DateTimeOffset? SendAt,
    string? Error,
    DateTimeOffset UpdatedAt);

/// <summary>Entwürfe und Postausgang (<c>mail_drafts</c>) — immer user-getrennt.</summary>
public sealed class MailDraftRepository
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly AppDb _db;
    private readonly IUserContext _user;

    public MailDraftRepository(AppDb db, IUserContext user)
    {
        _db = db;
        _user = user;
    }

    public async Task<IReadOnlyList<MailDraft>> ListAsync(CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.MailDrafts.AsNoTracking().Where(d => d.UserId == userId).ToListAsync(ct);
        return rows.OrderByDescending(d => d.UpdatedAt).Select(Map).ToList();
    }

    public async Task<MailDraft?> GetAsync(long id, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var row = await db.MailDrafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id && d.UserId == userId, ct);
        return row is null ? null : Map(row);
    }

    /// <summary>
    /// Legt einen Entwurf an oder überschreibt ihn. Liefert null, wenn der Entwurf nicht (mehr)
    /// änderbar ist: unbekannt, geplant oder gerade im Versand.
    /// </summary>
    public async Task<MailDraft?> SaveAsync(
        long? id, MailDraftContent content, DateTimeOffset? sendAt, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        MailDraftRow? row;
        if (id is null)
        {
            row = new MailDraftRow { UserId = userId, CreatedAt = now };
            db.MailDrafts.Add(row);
        }
        else
        {
            row = await db.MailDrafts.FirstOrDefaultAsync(d => d.Id == id && d.UserId == userId, ct);
            if (row is null || row.Status is MailDraftStatus.Scheduled or MailDraftStatus.Sending) return null;
        }

        row.AccountId = content.AccountId;
        row.ContentJson = JsonSerializer.Serialize(content, Json);
        row.Status = sendAt is null ? MailDraftStatus.Draft : MailDraftStatus.Scheduled;
        row.SendAt = sendAt;
        row.Error = null;
        row.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        return Map(row);
    }

    /// <summary>Holt eine geplante Mail zurück in die Entwürfe. False, wenn der Versand schon läuft.</summary>
    public Task<bool> UnscheduleAsync(long id, DateTimeOffset now, CancellationToken ct) =>
        SwitchAsync(id, MailDraftStatus.Scheduled, MailDraftStatus.Draft, null, now, ct);

    /// <summary>Beansprucht eine fällige Mail für genau einen Versand.</summary>
    public Task<bool> ClaimAsync(long id, DateTimeOffset now, CancellationToken ct) =>
        SwitchAsync(id, MailDraftStatus.Scheduled, MailDraftStatus.Sending, null, now, ct);

    public Task<bool> FailAsync(long id, string error, DateTimeOffset now, CancellationToken ct) =>
        SwitchAsync(id, MailDraftStatus.Sending, MailDraftStatus.Failed, error, now, ct);

    public async Task<bool> DeleteAsync(long id, bool sent, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        return await db.MailDrafts
            .Where(d => d.Id == id && d.UserId == userId && (sent || d.Status != MailDraftStatus.Sending))
            .ExecuteDeleteAsync(ct) > 0;
    }

    private async Task<bool> SwitchAsync(
        long id, string from, string to, string? error, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        return await db.MailDrafts.Where(d => d.Id == id && d.UserId == userId && d.Status == from)
            .ExecuteUpdateAsync(s => s
                .SetProperty(d => d.Status, to)
                .SetProperty(d => d.Error, error)
                .SetProperty(d => d.UpdatedAt, now), ct) > 0;
    }

    private static MailDraft Map(MailDraftRow r) => new(
        r.Id, r.Status, JsonSerializer.Deserialize<MailDraftContent>(r.ContentJson, Json)!, r.SendAt, r.Error, r.UpdatedAt);
}
