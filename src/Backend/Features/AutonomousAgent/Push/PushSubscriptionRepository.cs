using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.AutonomousAgent.Push;

public sealed class PushSubscriptionRepository
{
    private readonly AppDb _db;
    private readonly IUserContext _user;

    public PushSubscriptionRepository(AppDb db, IUserContext user)
    {
        _db = db;
        _user = user;
    }

    /// <summary>
    /// Legt die Subscription an oder übernimmt einen bestehenden Endpoint für den aktuellen User
    /// (ein Gerät = ein Endpoint; created_at bleibt beim Übernehmen erhalten).
    /// </summary>
    public async Task<PushSubscription> UpsertAsync(
        string endpoint,
        string p256dh,
        string auth,
        string? userAgent,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var row = await db.PushSubscriptions.FirstOrDefaultAsync(s => s.Endpoint == endpoint, ct);
        if (row is null)
        {
            row = new PushSubscriptionRow { Endpoint = endpoint, CreatedAt = now };
            db.PushSubscriptions.Add(row);
        }
        row.UserId = _user.UserId;
        row.P256dh = p256dh;
        row.Auth = auth;
        row.UserAgent = userAgent;
        await db.SaveChangesAsync(ct);

        return new PushSubscription(
            Id: row.Id,
            Endpoint: endpoint,
            P256dh: p256dh,
            Auth: auth,
            UserAgent: userAgent,
            CreatedAt: now,
            LastUsed: null);
    }

    public async Task<IReadOnlyList<PushSubscription>> ListAsync(CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.PushSubscriptions.AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderBy(s => s.Id)
            .ToListAsync(ct);
        return rows.Select(r => new PushSubscription(
            r.Id, r.Endpoint, r.P256dh, r.Auth, r.UserAgent, r.CreatedAt, r.LastUsed)).ToList();
    }

    public async Task<bool> DeleteAsync(long id, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        return await db.PushSubscriptions.Where(s => s.Id == id && s.UserId == userId).ExecuteDeleteAsync(ct) > 0;
    }

    public async Task<bool> DeleteByEndpointAsync(string endpoint, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        return await db.PushSubscriptions
            .Where(s => s.Endpoint == endpoint && s.UserId == userId)
            .ExecuteDeleteAsync(ct) > 0;
    }

    public async Task TouchAsync(long id, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        await db.PushSubscriptions.Where(s => s.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastUsed, now), ct);
    }
}
