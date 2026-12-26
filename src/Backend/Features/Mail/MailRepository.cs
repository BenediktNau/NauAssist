using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Mail;

/// <summary>Zugriff auf den Mail-Spiegel (<c>mail_messages</c>) — immer user-getrennt.</summary>
public sealed class MailRepository
{
    private readonly AppDb _db;
    private readonly IUserContext _user;

    public MailRepository(AppDb db, IUserContext user)
    {
        _db = db;
        _user = user;
    }

    /// <summary>
    /// Gleicht den Spiegel eines Ordner-Typs (Posteingang bzw. Gesendet) mit dem Server-Stand ab:
    /// neue Mails anlegen, Flags aktualisieren, auf dem Server verschwundene Mails entfernen.
    /// Liefert die Anzahl neu angelegter Zeilen.
    /// </summary>
    public async Task<int> SyncAsync(
        long accountId,
        MailDirection direction,
        IReadOnlyList<MailSummary> current,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var wire = Wire(direction);

        var existing = (await db.MailMessages
                .Where(m => m.UserId == userId && m.AccountId == accountId && m.Direction == wire)
                .ToListAsync(ct))
            .ToDictionary(m => (m.Folder, m.UidValidity, m.Uid));

        var inserted = 0;
        var seenKeys = new HashSet<(string, long, long)>();
        foreach (var m in current)
        {
            var key = (m.Folder, (long)m.UidValidity, (long)m.Uid);
            if (!seenKeys.Add(key)) continue;

            if (existing.TryGetValue(key, out var row))
            {
                row.Seen = m.Seen;
                row.Answered = m.Answered;
                continue;
            }

            db.MailMessages.Add(new MailMessageRow
            {
                UserId = userId,
                AccountId = accountId,
                Folder = m.Folder,
                UidValidity = m.UidValidity,
                Uid = m.Uid,
                Direction = wire,
                MessageId = m.MessageId,
                InReplyTo = m.InReplyTo,
                ReferencesJson = JsonSerializer.Serialize(m.References),
                FromAddress = m.FromAddress,
                FromName = m.FromName,
                ToAddresses = m.ToAddresses,
                Subject = m.Subject,
                Snippet = m.Snippet,
                ReceivedAt = m.ReceivedAt,
                Seen = m.Seen,
                Answered = m.Answered,
                Automated = m.Automated,
                CreatedAt = now,
            });
            inserted++;
        }

        db.MailMessages.RemoveRange(existing.Where(kv => !seenKeys.Contains(kv.Key)).Select(kv => kv.Value));

        await db.SaveChangesAsync(ct); // eine Transaktion
        return inserted;
    }

    /// <summary>
    /// Markiert eingehende Mails als beantwortet, wenn das \Answered-Flag gesetzt ist oder eine
    /// Mail in "Gesendet" per In-Reply-To/References auf sie verweist. Liefert die Anzahl.
    /// </summary>
    public async Task<int> DetectRepliesAsync(long accountId, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.MailMessages
            .Where(m => m.UserId == userId && m.AccountId == accountId)
            .ToListAsync(ct);

        // Message-ID -> frühester Zeitpunkt einer gesendeten Mail, die darauf verweist.
        var repliedTo = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        foreach (var sent in rows.Where(r => r.Direction == "out"))
        {
            var targets = (JsonSerializer.Deserialize<string[]>(sent.ReferencesJson) ?? []).AsEnumerable();
            if (sent.InReplyTo is not null) targets = targets.Append(sent.InReplyTo);
            foreach (var target in targets)
            {
                if (!repliedTo.TryGetValue(target, out var at) || sent.ReceivedAt < at)
                {
                    repliedTo[target] = sent.ReceivedAt;
                }
            }
        }

        var count = 0;
        foreach (var mail in rows.Where(r => r.Direction == "in" && r.RepliedAt is null))
        {
            if (mail.MessageId is not null && repliedTo.TryGetValue(mail.MessageId, out var at)) mail.RepliedAt = at;
            else if (mail.Answered) mail.RepliedAt = now;
            else continue;
            count++;
        }

        await db.SaveChangesAsync(ct);
        return count;
    }

    // Deaktivierte oder entfernte Postfächer: ihre gespiegelten Mails ruhen (keine Einstufung, keine Hinweise).
    private static IQueryable<MailMessageRow> ActiveAccountsOnly(
        NauAssistDbContext db, IQueryable<MailMessageRow> mails, string userId) =>
        mails.Where(m => db.SourceAccounts.Any(a =>
            a.Id == m.AccountId && a.UserId == userId && a.Kind == "imap" && a.Enabled));

    public async Task<IReadOnlyList<MailMessage>> ListPendingTriageAsync(int limit, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await ActiveAccountsOnly(db, db.MailMessages.AsNoTracking(), userId)
            .Where(m => m.UserId == userId && m.Direction == "in" && m.TriagedAt == null)
            .OrderByDescending(m => m.ReceivedAt)
            .Take(limit)
            .ToListAsync(ct);
        return rows.Select(Map).ToList();
    }

    public async Task SetTriageAsync(
        long id, MailImportance importance, bool needsReply, string? reason, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var wire = importance.ToWire();
        await db.MailMessages.Where(m => m.Id == id && m.UserId == userId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.TriagedAt, (DateTimeOffset?)now)
                .SetProperty(m => m.Importance, m => m.RuleImportance ?? wire)
                .SetProperty(m => m.NeedsReply, needsReply)
                .SetProperty(m => m.TriageReason, reason), ct);
    }

    /// <summary>Eingehende Mails, die eine Antwort brauchen und noch keine haben.</summary>
    public async Task<IReadOnlyList<MailMessage>> ListUnansweredAsync(bool importantOnly, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var query = ActiveAccountsOnly(db, db.MailMessages.AsNoTracking(), userId)
            .Where(m => m.UserId == userId && m.Direction == "in" && m.NeedsReply
                && m.RepliedAt == null && m.DismissedAt == null);
        if (importantOnly) query = query.Where(m => m.Importance == "high");
        var rows = await query.OrderBy(m => m.ReceivedAt).ToListAsync(ct);
        return rows.Select(Map).ToList();
    }

    /// <summary>Wichtige, unbeantwortete Mails, die älter als <paramref name="receivedBefore"/> sind und noch keinen Hinweis hatten.</summary>
    public async Task<IReadOnlyList<MailMessage>> ListDueNudgesAsync(DateTimeOffset receivedBefore, CancellationToken ct)
    {
        var open = await ListUnansweredAsync(importantOnly: true, ct);
        return open.Where(m => m.NudgedAt is null && m.ReceivedAt <= receivedBefore).ToList();
    }

    public async Task MarkNudgedAsync(IReadOnlyList<long> ids, DateTimeOffset now, CancellationToken ct)
    {
        if (ids.Count == 0) return;
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        await db.MailMessages.Where(m => m.UserId == userId && ids.Contains(m.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.NudgedAt, (DateTimeOffset?)now), ct);
    }

    /// <summary>In der App beantwortet: gilt sofort, nicht erst nach dem nächsten Abgleich.</summary>
    public async Task MarkRepliedAsync(long accountId, string messageId, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        await db.MailMessages
            .Where(m => m.UserId == userId && m.AccountId == accountId && m.MessageId == messageId && m.RepliedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.RepliedAt, (DateTimeOffset?)now), ct);
    }

    /// <summary>User will an diese Mail nicht mehr erinnert werden.</summary>
    public async Task<bool> DismissAsync(long accountId, string folder, uint uid, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        long uidValue = uid;
        return await db.MailMessages
            .Where(m => m.UserId == userId && m.AccountId == accountId && m.Folder == folder && m.Uid == uidValue)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.DismissedAt, (DateTimeOffset?)now), ct) > 0;
    }

    /// <summary>Entfernt eine Mail aus dem Spiegel (z.B. nach dem Verschieben aus dem Posteingang).</summary>
    public async Task RemoveAsync(long accountId, string folder, uint uid, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        long uidValue = uid;
        await db.MailMessages
            .Where(m => m.UserId == userId && m.AccountId == accountId && m.Folder == folder && m.Uid == uidValue)
            .ExecuteDeleteAsync(ct);
    }

    public async Task<IReadOnlyList<MailMessage>> ListAllAsync(CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.MailMessages.AsNoTracking()
            .Where(m => m.UserId == userId)
            .OrderBy(m => m.ReceivedAt)
            .ToListAsync(ct);
        return rows.Select(Map).ToList();
    }

    /// <summary>Einstufung eingehender Mails nach Postfach und Message-ID (für die Liste im Mail-Client).</summary>
    public async Task<IReadOnlyDictionary<(long AccountId, string MessageId), MailTriageInfo>> ListTriageAsync(CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.MailMessages.AsNoTracking()
            .Where(m => m.UserId == userId && m.Direction == "in" && m.MessageId != null && m.TriagedAt != null)
            .Select(m => new { m.AccountId, m.MessageId, m.Importance, m.NeedsReply, m.RepliedAt, m.DismissedAt, m.TriageReason })
            .ToListAsync(ct);
        return rows.GroupBy(r => (r.AccountId, r.MessageId!)).ToDictionary(
            g => g.Key,
            g => g.Select(r => new MailTriageInfo(
                r.Importance, r.NeedsReply && r.RepliedAt == null && r.DismissedAt == null, r.TriageReason)).First());
    }

    /// <summary>Zieht den Gelesen-Status im Spiegel sofort nach (sonst erst beim nächsten Abgleich).</summary>
    public async Task SetSeenAsync(long accountId, string folder, IReadOnlyList<uint> uids, bool seen, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var ids = uids.Select(u => (long)u).ToList();
        await db.MailMessages
            .Where(m => m.UserId == userId && m.AccountId == accountId && m.Folder == folder && ids.Contains(m.Uid))
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Seen, seen), ct);
    }

    private static string Wire(MailDirection d) => d == MailDirection.In ? "in" : "out";

    internal static MailMessage Map(MailMessageRow r) => new(
        Id: r.Id,
        AccountId: r.AccountId,
        Folder: r.Folder,
        UidValidity: (uint)r.UidValidity,
        Uid: (uint)r.Uid,
        Direction: r.Direction == "out" ? MailDirection.Out : MailDirection.In,
        MessageId: r.MessageId,
        InReplyTo: r.InReplyTo,
        References: JsonSerializer.Deserialize<string[]>(r.ReferencesJson) ?? [],
        FromAddress: r.FromAddress,
        FromName: r.FromName,
        ToAddresses: r.ToAddresses,
        Subject: r.Subject,
        Snippet: r.Snippet,
        ReceivedAt: r.ReceivedAt,
        Seen: r.Seen,
        Answered: r.Answered,
        Automated: r.Automated,
        TriagedAt: r.TriagedAt,
        Importance: r.Importance is null ? null : MailImportanceExtensions.ParseWire(r.Importance),
        NeedsReply: r.NeedsReply,
        TriageReason: r.TriageReason,
        RepliedAt: r.RepliedAt,
        NudgedAt: r.NudgedAt,
        DismissedAt: r.DismissedAt);
}
