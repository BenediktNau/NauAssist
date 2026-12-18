using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.AutonomousAgent.Sources.WhatsApp;

/// <summary>
/// Ordnet Sidecar-Sessions ihrem Besitzer zu. Der Sidecar selbst kennt keine User — ohne
/// diese Zuordnung könnte jeder eingeloggte User mit einer fremden Session-ID Chats lesen,
/// Nachrichten senden oder die Session löschen.
/// </summary>
public sealed partial class WhatsAppSessionRepository
{
    private readonly AppDb _db;
    private readonly IUserContext _user;

    public WhatsAppSessionRepository(AppDb db, IUserContext user)
    {
        _db = db;
        _user = user;
    }

    /// <summary>
    /// Session-IDs landen im Sidecar als Verzeichnisname — daher strikt auf ein harmloses
    /// Alphabet begrenzen (kein Path-Traversal über <c>../</c>).
    /// </summary>
    public static bool IsValidId(string? sessionId) =>
        sessionId is not null && SessionIdRegex().IsMatch(sessionId);

    /// <summary>Trägt die Session für den aktuellen User ein. False, wenn sie bereits einem anderen gehört.</summary>
    public async Task<bool> ClaimAsync(string sessionId, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var existing = await db.WhatsAppSessions.AsNoTracking()
            .FirstOrDefaultAsync(s => s.SessionId == sessionId, ct);
        if (existing is not null) return existing.UserId == userId;

        db.WhatsAppSessions.Add(new WhatsAppSessionRow { SessionId = sessionId, UserId = userId, CreatedAt = now });
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            // Gleichzeitig von einem anderen Request eingetragen — maßgeblich ist, wem sie jetzt gehört.
            return await IsOwnedAsync(sessionId, ct);
        }
    }

    public async Task<bool> IsOwnedAsync(string sessionId, CancellationToken ct)
    {
        if (!IsValidId(sessionId)) return false;
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        return await db.WhatsAppSessions.AsNoTracking()
            .AnyAsync(s => s.SessionId == sessionId && s.UserId == userId, ct);
    }

    public async Task ReleaseAsync(string sessionId, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        await db.WhatsAppSessions.Where(s => s.SessionId == sessionId && s.UserId == userId).ExecuteDeleteAsync(ct);
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex SessionIdRegex();
}
