using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.AutonomousAgent.Sources;

/// <summary>
/// Sync-Cursor je Quelle und Account. Ein fehlender Account (<c>null</c>) wird als 0 gespeichert,
/// weil die Account-ID Teil des Primärschlüssels ist.
/// </summary>
public sealed class SourceCursorRepository
{
    private readonly AppDb _db;
    private readonly IUserContext _user;

    public SourceCursorRepository(AppDb db, IUserContext user)
    {
        _db = db;
        _user = user;
    }

    public async Task<string?> GetAsync(string source, long? accountId, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var account = accountId ?? 0;
        return await db.SourceCursors.AsNoTracking()
            .Where(c => c.UserId == userId && c.Source == source && c.AccountId == account)
            .Select(c => c.Cursor)
            .FirstOrDefaultAsync(ct);
    }

    public async Task SetAsync(string source, long? accountId, string cursor, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var account = accountId ?? 0;
        var row = await db.SourceCursors
            .FirstOrDefaultAsync(c => c.UserId == userId && c.Source == source && c.AccountId == account, ct);
        if (row is null)
        {
            row = new SourceCursorRow { UserId = userId, Source = source, AccountId = account };
            db.SourceCursors.Add(row);
        }
        row.Cursor = cursor;
        row.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(string source, long? accountId, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var account = accountId ?? 0;
        await db.SourceCursors
            .Where(c => c.UserId == userId && c.Source == source && c.AccountId == account)
            .ExecuteDeleteAsync(ct);
    }
}
