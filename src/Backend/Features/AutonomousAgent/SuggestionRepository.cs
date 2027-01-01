using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.AutonomousAgent;

public sealed class SuggestionRepository
{
    private const string Pending = "pending";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly AppDb _db;
    private readonly IUserContext _user;

    public SuggestionRepository(AppDb db, IUserContext user)
    {
        _db = db;
        _user = user;
    }

    public async Task<Suggestion> InsertAsync(
        string source,
        string sourceRef,
        string intent,
        string? topic,
        string? requester,
        string? quotedText,
        IReadOnlyList<SuggestionSlot> slots,
        string draftReply,
        IReadOnlyDictionary<string, string>? replyMetadata,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var row = new SuggestionRow
        {
            UserId = _user.UserId,
            Source = source,
            SourceRef = sourceRef,
            Intent = intent,
            Topic = topic,
            Requester = requester,
            QuotedText = quotedText,
            SlotsJson = JsonSerializer.Serialize(slots, JsonOpts),
            DraftReply = draftReply,
            ReplyMetadataJson = replyMetadata is null ? null : JsonSerializer.Serialize(replyMetadata, JsonOpts),
            Status = Pending,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Suggestions.Add(row);
        await db.SaveChangesAsync(ct);

        return new Suggestion(
            Id: row.Id,
            Source: source,
            SourceRef: sourceRef,
            Intent: intent,
            Topic: topic,
            Requester: requester,
            QuotedText: quotedText,
            Slots: slots,
            DraftReply: draftReply,
            Status: SuggestionStatus.Pending,
            PickedSlot: null,
            CreatedAt: now,
            UpdatedAt: now,
            RespondedAt: null,
            ReplyMetadata: replyMetadata);
    }

    public async Task<Suggestion?> GetAsync(long id, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var row = await db.Suggestions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id && s.UserId == userId, ct);
        return row is null ? null : MapToDomain(row);
    }

    public async Task<IReadOnlyList<Suggestion>> ListAsync(
        SuggestionStatus? statusFilter,
        int take,
        CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var query = db.Suggestions.AsNoTracking().Where(s => s.UserId == userId);
        if (statusFilter is not null)
        {
            var status = statusFilter.Value.ToWire();
            query = query.Where(s => s.Status == status);
        }
        var rows = await query.OrderByDescending(s => s.Id).Take(take).ToListAsync(ct);
        return rows.Select(MapToDomain).ToList();
    }

    public async Task<Suggestion?> FindOpenByThreadAsync(
        string source,
        string sourceRef,
        DateTimeOffset notOlderThan,
        CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var row = await db.Suggestions.AsNoTracking()
            .Where(s => s.UserId == userId
                && s.Source == source
                && s.SourceRef == sourceRef
                && s.Status == Pending
                && s.CreatedAt >= notOlderThan)
            .OrderByDescending(s => s.Id)
            .FirstOrDefaultAsync(ct);
        return row is null ? null : MapToDomain(row);
    }

    public async Task<bool> PickAsync(long id, int slotIndex, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        return await db.Suggestions
            .Where(s => s.Id == id && s.UserId == userId && s.Status == Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.PickedSlot, (int?)slotIndex)
                .SetProperty(x => x.UpdatedAt, now), ct) > 0;
    }

    /// <summary>
    /// Aktualisiert eine bestehende <c>pending</c>-Suggestion mit neuem Topic/Requester/QuotedText/Slots/Draft.
    /// Wird vom Reasoner genutzt, wenn innerhalb 24 h im selben Thread weitergeschrieben wurde.
    /// </summary>
    public async Task<bool> UpdateContentAsync(
        long id,
        string? topic,
        string? requester,
        string? quotedText,
        IReadOnlyList<SuggestionSlot> slots,
        string draftReply,
        IReadOnlyDictionary<string, string>? replyMetadata,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var slotsJson = JsonSerializer.Serialize(slots, JsonOpts);
        var metaJson = replyMetadata is null ? null : JsonSerializer.Serialize(replyMetadata, JsonOpts);
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        return await db.Suggestions
            .Where(s => s.Id == id && s.UserId == userId && s.Status == Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Topic, topic)
                .SetProperty(x => x.Requester, requester)
                .SetProperty(x => x.QuotedText, quotedText)
                .SetProperty(x => x.SlotsJson, slotsJson)
                .SetProperty(x => x.DraftReply, draftReply)
                .SetProperty(x => x.ReplyMetadataJson, x => metaJson ?? x.ReplyMetadataJson)
                .SetProperty(x => x.PickedSlot, (int?)null)
                .SetProperty(x => x.UpdatedAt, now), ct) > 0;
    }

    public async Task<bool> UpdateDraftAsync(long id, string draftReply, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        return await db.Suggestions
            .Where(s => s.Id == id && s.UserId == userId && s.Status == Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.DraftReply, draftReply)
                .SetProperty(x => x.UpdatedAt, now), ct) > 0;
    }

    public async Task<bool> SetStatusAsync(
        long id,
        SuggestionStatus newStatus,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var status = newStatus.ToWire();
        var query = db.Suggestions.Where(s => s.Id == id && s.UserId == userId);

        // responded_at wird nur beim Wechsel auf "responded" gesetzt und sonst nicht angefasst.
        var affected = newStatus == SuggestionStatus.Responded
            ? await query.ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, status)
                .SetProperty(x => x.RespondedAt, (DateTimeOffset?)now)
                .SetProperty(x => x.UpdatedAt, now), ct)
            : await query.ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, status)
                .SetProperty(x => x.UpdatedAt, now), ct);
        return affected > 0;
    }

    /// <summary>Setzt alle <c>pending</c>-Einträge, die älter als <paramref name="cutoff"/> sind, auf <c>dismissed</c>.</summary>
    public async Task<int> ExpirePendingAsync(DateTimeOffset cutoff, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        return await db.Suggestions
            .Where(s => s.UserId == userId && s.Status == Pending && s.CreatedAt < cutoff)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, "dismissed")
                .SetProperty(x => x.UpdatedAt, now), ct);
    }

    /// <summary>Setzt offene Vorschläge auf <c>dismissed</c>, deren Zeiten alle vorbei sind.</summary>
    public async Task<int> ExpirePastAsync(DateTimeOffset now, CancellationToken ct)
    {
        var expired = 0;
        foreach (var s in (await ListAsync(SuggestionStatus.Pending, 500, ct)).Where(s => s.IsPast(now)))
        {
            if (await SetStatusAsync(s.Id, SuggestionStatus.Dismissed, now, ct)) expired++;
        }
        return expired;
    }

    private static Suggestion MapToDomain(SuggestionRow r)
    {
        var slots = string.IsNullOrEmpty(r.SlotsJson)
            ? Array.Empty<SuggestionSlot>()
            : JsonSerializer.Deserialize<SuggestionSlot[]>(r.SlotsJson, JsonOpts)
              ?? Array.Empty<SuggestionSlot>();

        IReadOnlyDictionary<string, string>? meta = null;
        if (!string.IsNullOrEmpty(r.ReplyMetadataJson))
        {
            meta = JsonSerializer.Deserialize<Dictionary<string, string>>(r.ReplyMetadataJson, JsonOpts);
        }

        return new Suggestion(
            Id: r.Id,
            Source: r.Source,
            SourceRef: r.SourceRef,
            Intent: r.Intent,
            Topic: r.Topic,
            Requester: r.Requester,
            QuotedText: r.QuotedText,
            Slots: slots,
            DraftReply: r.DraftReply,
            Status: SuggestionStatusExtensions.ParseWire(r.Status),
            PickedSlot: r.PickedSlot,
            CreatedAt: r.CreatedAt,
            UpdatedAt: r.UpdatedAt,
            RespondedAt: r.RespondedAt,
            ReplyMetadata: meta);
    }
}
