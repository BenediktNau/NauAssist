using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Chat;

public sealed class ChatClearMarkerRepository : IChatClearMarkerSource
{
    private readonly AppDb _db;
    private readonly IUserContext _user;

    public ChatClearMarkerRepository(AppDb db, IUserContext user)
    {
        _db = db;
        _user = user;
    }

    public async Task<DateTimeOffset?> GetLatestCreatedAtSinceAsync(string sessionId, DateTimeOffset since, CancellationToken ct)
    {
        var latest = await GetLatestSinceAsync(sessionId, since, ct);
        return latest?.CreatedAt;
    }

    public async Task<ChatClearMarker> AddAsync(string sessionId, DateTimeOffset createdAt, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var row = new ChatClearMarkerRow { UserId = _user.UserId, SessionId = sessionId, CreatedAt = createdAt };
        db.ChatClearMarkers.Add(row);
        await db.SaveChangesAsync(ct);
        return new ChatClearMarker(row.Id, sessionId, createdAt);
    }

    public async Task<ChatClearMarker?> GetLatestSinceAsync(string sessionId, DateTimeOffset since, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var row = await db.ChatClearMarkers.AsNoTracking()
            .Where(m => m.UserId == userId && m.SessionId == sessionId && m.CreatedAt > since)
            .OrderByDescending(m => m.CreatedAt)
            .FirstOrDefaultAsync(ct);
        return row is null ? null : MapToDomain(row);
    }

    public async Task<IReadOnlyList<ChatClearMarker>> GetAllSinceAsync(string sessionId, DateTimeOffset since, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.ChatClearMarkers.AsNoTracking()
            .Where(m => m.UserId == userId && m.SessionId == sessionId && m.CreatedAt > since)
            .OrderBy(m => m.CreatedAt)
            .ToListAsync(ct);
        return rows.Select(MapToDomain).ToList();
    }

    private static ChatClearMarker MapToDomain(ChatClearMarkerRow r) => new(r.Id, r.SessionId, r.CreatedAt);
}
