using System.Text.Json;
using Dapper;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Mail;

/// <summary>Dapper-Zugriff auf den Mail-Spiegel (<c>mail_messages</c>) — immer user-getrennt.</summary>
public sealed class MailRepository
{
    private const string Columns =
        "id, account_id, folder, uid_validity, uid, direction, message_id, in_reply_to, references_json, " +
        "from_address, from_name, to_addresses, subject, snippet, received_at, seen, answered, automated, " +
        "triaged_at, importance, needs_reply, triage_reason, replied_at, nudged_at, dismissed_at";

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
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        var existing = (await conn.QueryAsync<KeyRow>(new CommandDefinition(
            "SELECT id, folder, uid_validity, uid FROM mail_messages WHERE user_id = @userId AND account_id = @accountId AND direction = @direction;",
            new { userId = _user.UserId, accountId, direction = Wire(direction) },
            tx, cancellationToken: ct))).ToDictionary(r => (r.folder, r.uid_validity, r.uid), r => r.id);

        var inserted = 0;
        var seenKeys = new HashSet<(string, long, long)>();
        foreach (var m in current)
        {
            var key = (m.Folder, (long)m.UidValidity, (long)m.Uid);
            seenKeys.Add(key);

            if (existing.TryGetValue(key, out var id))
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE mail_messages SET seen = @seen, answered = @answered WHERE id = @id;",
                    new { id, seen = m.Seen ? 1 : 0, answered = m.Answered ? 1 : 0 },
                    tx, cancellationToken: ct));
                continue;
            }

            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO mail_messages(user_id, account_id, folder, uid_validity, uid, direction, message_id,
                    in_reply_to, references_json, from_address, from_name, to_addresses, subject, snippet,
                    received_at, seen, answered, automated, created_at)
                VALUES(@userId, @accountId, @folder, @uidValidity, @uid, @direction, @messageId,
                    @inReplyTo, @referencesJson, @fromAddress, @fromName, @toAddresses, @subject, @snippet,
                    @receivedAt, @seen, @answered, @automated, @now);
                """,
                new
                {
                    userId = _user.UserId,
                    accountId,
                    folder = m.Folder,
                    uidValidity = (long)m.UidValidity,
                    uid = (long)m.Uid,
                    direction = Wire(direction),
                    messageId = m.MessageId,
                    inReplyTo = m.InReplyTo,
                    referencesJson = JsonSerializer.Serialize(m.References),
                    fromAddress = m.FromAddress,
                    fromName = m.FromName,
                    toAddresses = m.ToAddresses,
                    subject = m.Subject,
                    snippet = m.Snippet,
                    receivedAt = m.ReceivedAt.ToString("O"),
                    seen = m.Seen ? 1 : 0,
                    answered = m.Answered ? 1 : 0,
                    automated = m.Automated ? 1 : 0,
                    now = now.ToString("O"),
                },
                tx, cancellationToken: ct));
            inserted++;
        }

        var stale = existing.Where(kv => !seenKeys.Contains(kv.Key)).Select(kv => kv.Value).ToList();
        if (stale.Count > 0)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "DELETE FROM mail_messages WHERE id IN @ids;", new { ids = stale }, tx, cancellationToken: ct));
        }

        tx.Commit();
        return inserted;
    }

    /// <summary>
    /// Markiert eingehende Mails als beantwortet, wenn das \Answered-Flag gesetzt ist oder eine
    /// Mail in "Gesendet" per In-Reply-To/References auf sie verweist. Liefert die Anzahl.
    /// </summary>
    public async Task<int> DetectRepliesAsync(long accountId, DateTimeOffset now, CancellationToken ct)
    {
        using var conn = _db.OpenConnection();
        var rows = (await conn.QueryAsync<Row>(new CommandDefinition(
            $"SELECT {Columns} FROM mail_messages WHERE user_id = @userId AND account_id = @accountId;",
            new { userId = _user.UserId, accountId },
            cancellationToken: ct))).Select(Map).ToList();

        // Message-ID -> frühester Zeitpunkt einer gesendeten Mail, die darauf verweist.
        var repliedTo = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        foreach (var sent in rows.Where(r => r.Direction == MailDirection.Out))
        {
            var targets = sent.References.AsEnumerable();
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
        foreach (var mail in rows.Where(r => r.Direction == MailDirection.In && r.RepliedAt is null))
        {
            DateTimeOffset? repliedAt = null;
            if (mail.MessageId is not null && repliedTo.TryGetValue(mail.MessageId, out var at)) repliedAt = at;
            else if (mail.Answered) repliedAt = now;
            if (repliedAt is null) continue;

            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE mail_messages SET replied_at = @repliedAt WHERE id = @id;",
                new { id = mail.Id, repliedAt = repliedAt.Value.ToString("O") },
                cancellationToken: ct));
            count++;
        }
        return count;
    }

    // Deaktivierte oder entfernte Postfächer: ihre gespiegelten Mails ruhen (keine Einstufung, keine Hinweise).
    private const string ActiveAccount =
        "account_id IN (SELECT id FROM source_accounts WHERE user_id = @userId AND kind = 'imap' AND enabled = 1)";

    public async Task<IReadOnlyList<MailMessage>> ListPendingTriageAsync(int limit, CancellationToken ct)
    {
        using var conn = _db.OpenConnection();
        var rows = await conn.QueryAsync<Row>(new CommandDefinition(
            $"""
            SELECT {Columns} FROM mail_messages
            WHERE user_id = @userId AND direction = 'in' AND triaged_at IS NULL
              AND {ActiveAccount}
            ORDER BY received_at DESC LIMIT @limit;
            """,
            new { userId = _user.UserId, limit },
            cancellationToken: ct));
        return rows.Select(Map).ToList();
    }

    public async Task SetTriageAsync(
        long id, MailImportance importance, bool needsReply, string? reason, DateTimeOffset now, CancellationToken ct)
    {
        using var conn = _db.OpenConnection();
        await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE mail_messages
            SET triaged_at = @now, importance = @importance, needs_reply = @needsReply, triage_reason = @reason
            WHERE id = @id AND user_id = @userId;
            """,
            new
            {
                id,
                userId = _user.UserId,
                now = now.ToString("O"),
                importance = importance.ToWire(),
                needsReply = needsReply ? 1 : 0,
                reason,
            },
            cancellationToken: ct));
    }

    /// <summary>Eingehende Mails, die eine Antwort brauchen und noch keine haben.</summary>
    public async Task<IReadOnlyList<MailMessage>> ListUnansweredAsync(bool importantOnly, CancellationToken ct)
    {
        using var conn = _db.OpenConnection();
        var rows = await conn.QueryAsync<Row>(new CommandDefinition(
            $"""
            SELECT {Columns} FROM mail_messages
            WHERE user_id = @userId AND direction = 'in' AND needs_reply = 1
              AND replied_at IS NULL AND dismissed_at IS NULL
              AND {ActiveAccount}
              AND (@importantOnly = 0 OR importance = 'high')
            ORDER BY received_at ASC;
            """,
            new { userId = _user.UserId, importantOnly = importantOnly ? 1 : 0 },
            cancellationToken: ct));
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
        using var conn = _db.OpenConnection();
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE mail_messages SET nudged_at = @now WHERE user_id = @userId AND id IN @ids;",
            new { userId = _user.UserId, ids, now = now.ToString("O") },
            cancellationToken: ct));
    }

    /// <summary>User will an diese Mail nicht mehr erinnert werden.</summary>
    public async Task<bool> DismissAsync(long accountId, string folder, uint uid, DateTimeOffset now, CancellationToken ct)
    {
        using var conn = _db.OpenConnection();
        var affected = await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE mail_messages SET dismissed_at = @now
            WHERE user_id = @userId AND account_id = @accountId AND folder = @folder AND uid = @uid;
            """,
            new { userId = _user.UserId, accountId, folder, uid = (long)uid, now = now.ToString("O") },
            cancellationToken: ct));
        return affected > 0;
    }

    /// <summary>Entfernt eine Mail aus dem Spiegel (z.B. nach dem Verschieben aus dem Posteingang).</summary>
    public async Task RemoveAsync(long accountId, string folder, uint uid, CancellationToken ct)
    {
        using var conn = _db.OpenConnection();
        await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM mail_messages WHERE user_id = @userId AND account_id = @accountId AND folder = @folder AND uid = @uid;",
            new { userId = _user.UserId, accountId, folder, uid = (long)uid },
            cancellationToken: ct));
    }

    public async Task<IReadOnlyList<MailMessage>> ListAllAsync(CancellationToken ct)
    {
        using var conn = _db.OpenConnection();
        var rows = await conn.QueryAsync<Row>(new CommandDefinition(
            $"SELECT {Columns} FROM mail_messages WHERE user_id = @userId ORDER BY received_at ASC;",
            new { userId = _user.UserId },
            cancellationToken: ct));
        return rows.Select(Map).ToList();
    }

    private static string Wire(MailDirection d) => d == MailDirection.In ? "in" : "out";

    private static MailMessage Map(Row r) => new(
        Id: r.id,
        AccountId: r.account_id,
        Folder: r.folder,
        UidValidity: (uint)r.uid_validity,
        Uid: (uint)r.uid,
        Direction: r.direction == "out" ? MailDirection.Out : MailDirection.In,
        MessageId: r.message_id,
        InReplyTo: r.in_reply_to,
        References: JsonSerializer.Deserialize<string[]>(r.references_json) ?? [],
        FromAddress: r.from_address,
        FromName: r.from_name,
        ToAddresses: r.to_addresses,
        Subject: r.subject,
        Snippet: r.snippet,
        ReceivedAt: DateTimeOffset.Parse(r.received_at),
        Seen: r.seen != 0,
        Answered: r.answered != 0,
        Automated: r.automated != 0,
        TriagedAt: ParseDate(r.triaged_at),
        Importance: r.importance is null ? null : MailImportanceExtensions.ParseWire(r.importance),
        NeedsReply: r.needs_reply != 0,
        TriageReason: r.triage_reason,
        RepliedAt: ParseDate(r.replied_at),
        NudgedAt: ParseDate(r.nudged_at),
        DismissedAt: ParseDate(r.dismissed_at));

    private static DateTimeOffset? ParseDate(string? s) => s is null ? null : DateTimeOffset.Parse(s);

    private sealed record KeyRow(long id, string folder, long uid_validity, long uid);

    private sealed class Row
    {
        public long id { get; set; }
        public long account_id { get; set; }
        public string folder { get; set; } = "";
        public long uid_validity { get; set; }
        public long uid { get; set; }
        public string direction { get; set; } = "in";
        public string? message_id { get; set; }
        public string? in_reply_to { get; set; }
        public string references_json { get; set; } = "[]";
        public string from_address { get; set; } = "";
        public string from_name { get; set; } = "";
        public string to_addresses { get; set; } = "";
        public string subject { get; set; } = "";
        public string snippet { get; set; } = "";
        public string received_at { get; set; } = "";
        public long seen { get; set; }
        public long answered { get; set; }
        public long automated { get; set; }
        public string? triaged_at { get; set; }
        public string? importance { get; set; }
        public long needs_reply { get; set; }
        public string? triage_reason { get; set; }
        public string? replied_at { get; set; }
        public string? nudged_at { get; set; }
        public string? dismissed_at { get; set; }
    }
}
