using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Infrastructure.Auth;

public sealed record UserRecord(
    string Id,
    string? Username,
    string? Email,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastSeenAt);

public sealed class UserRepository
{
    private readonly AppDb _db;

    public UserRepository(AppDb db)
    {
        _db = db;
    }

    /// <summary>
    /// Provisioning: legt den User beim ersten authentifizierten Request an
    /// bzw. aktualisiert Username/E-Mail/last_seen (Keycloak ist Source-of-Truth).
    /// </summary>
    public async Task UpsertAsync(string id, string? username, string? email, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var updated = await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(u => u.Username, username)
            .SetProperty(u => u.Email, email)
            .SetProperty(u => u.LastSeenAt, now), ct);
        if (updated > 0) return;

        db.Users.Add(new UserRow { Id = id, Username = username, Email = email, CreatedAt = now, LastSeenAt = now });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Paralleler erster Request desselben Users hat die Zeile bereits angelegt.
        }
    }

    /// <summary>Alle bekannten User — der Scheduler iteriert darüber (ein Scope pro User).</summary>
    public async Task<IReadOnlyList<UserRecord>> ListAsync(CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var rows = await db.Users.AsNoTracking().OrderBy(u => u.CreatedAt).ToListAsync(ct);
        return rows.Select(r => new UserRecord(r.Id, r.Username, r.Email, r.CreatedAt, r.LastSeenAt)).ToList();
    }
}
