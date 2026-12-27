using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Chat;

public sealed class MessageRepository
{
    private readonly AppDb _db;
    private readonly IUserContext _user;

    public MessageRepository(AppDb db, IUserContext user)
    {
        _db = db;
        _user = user;
    }

    /// <summary>
    /// So lange bleiben Fotos gespeichert. Der Chat zeigt nur den laufenden Tag — danach braucht sie niemand mehr.
    /// </summary>
    public static readonly TimeSpan ImageRetention = TimeSpan.FromDays(2);

    public async Task<Message> AddAsync(Message msg, CancellationToken ct, IReadOnlyList<LlmImage>? images = null)
    {
        await using var db = _db.CreateContext();
        var row = new MessageRow
        {
            UserId = _user.UserId,
            SessionId = msg.SessionId,
            Role = msg.Role.ToString().ToLowerInvariant(),
            Content = msg.Content,
            ProposalsJson = msg.ProposalsJson,
            Incomplete = msg.Incomplete,
            CreatedAt = msg.CreatedAt,
        };
        db.Messages.Add(row);
        if (images is not { Count: > 0 })
        {
            await db.SaveChangesAsync(ct);
            return msg with { Id = row.Id };
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        db.MessageImages.AddRange(images.Select(i => new MessageImageRow
        {
            UserId = row.UserId,
            MessageId = row.Id,
            ContentType = i.ContentType,
            Data = i.Data,
            CreatedAt = msg.CreatedAt,
        }));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return msg with { Id = row.Id };
    }

    public async Task<IReadOnlyList<Message>> GetRecentAsync(string sessionId, int take, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.Messages.AsNoTracking()
            .Where(m => m.UserId == userId && m.SessionId == sessionId)
            .OrderByDescending(m => m.Id)
            .Take(take)
            .ToListAsync(ct);
        return rows.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlyList<Message>> GetSinceAsync(string sessionId, DateTimeOffset since, int take, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.Messages.AsNoTracking()
            .Where(m => m.UserId == userId && m.SessionId == sessionId && m.CreatedAt > since)
            .OrderByDescending(m => m.Id)
            .Take(take)
            .ToListAsync(ct);
        return rows.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlyList<Message>> GetAllSinceAsync(string sessionId, DateTimeOffset since, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.Messages.AsNoTracking()
            .Where(m => m.UserId == userId && m.SessionId == sessionId && m.CreatedAt >= since)
            .OrderBy(m => m.Id)
            .ToListAsync(ct);
        return rows.Select(MapToDomain).ToList();
    }

    /// <summary>Fotos der Nachrichten (nur Kennungen), je Nachricht in Sendereihenfolge.</summary>
    public async Task<ILookup<long, long>> GetImageIdsAsync(IReadOnlyCollection<long> messageIds, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.MessageImages.AsNoTracking()
            .Where(i => i.UserId == userId && messageIds.Contains(i.MessageId))
            .OrderBy(i => i.Id)
            .Select(i => new { i.MessageId, i.Id })
            .ToListAsync(ct);
        return rows.ToLookup(r => r.MessageId, r => r.Id);
    }

    public async Task<LlmImage?> GetImageAsync(long id, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        return await db.MessageImages.AsNoTracking()
            .Where(i => i.UserId == userId && i.Id == id)
            .Select(i => new LlmImage(i.ContentType, i.Data))
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>Löscht abgelaufene Fotos aller User.</summary>
    public async Task DeleteExpiredImagesAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var limit = now - ImageRetention;
        await db.MessageImages.Where(i => i.CreatedAt < limit).ExecuteDeleteAsync(ct);
    }

    public async Task MarkIncompleteAsync(long id, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        await db.Messages.Where(m => m.Id == id && m.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Incomplete, true), ct);
    }

    private static Message MapToDomain(MessageRow r) => new(
        Id: r.Id,
        SessionId: r.SessionId,
        Role: Enum.Parse<MessageRole>(r.Role, ignoreCase: true),
        Content: r.Content,
        ProposalsJson: r.ProposalsJson,
        Incomplete: r.Incomplete,
        CreatedAt: r.CreatedAt);
}
