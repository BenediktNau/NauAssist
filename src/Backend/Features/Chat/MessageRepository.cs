using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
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

    public async Task<Message> AddAsync(Message msg, CancellationToken ct)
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
        await db.SaveChangesAsync(ct);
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
