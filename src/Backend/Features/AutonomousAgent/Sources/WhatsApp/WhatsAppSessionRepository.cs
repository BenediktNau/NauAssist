using System.Text.RegularExpressions;
using Dapper;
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
        using var conn = _db.OpenConnection();
        await conn.ExecuteAsync(new CommandDefinition(
            "INSERT OR IGNORE INTO whatsapp_sessions(session_id, user_id, created_at) VALUES(@sessionId, @userId, @now);",
            new { sessionId, userId = _user.UserId, now = now.ToString("O") },
            cancellationToken: ct));
        return await IsOwnedAsync(conn, sessionId, ct);
    }

    public async Task<bool> IsOwnedAsync(string sessionId, CancellationToken ct)
    {
        if (!IsValidId(sessionId)) return false;
        using var conn = _db.OpenConnection();
        return await IsOwnedAsync(conn, sessionId, ct);
    }

    public async Task ReleaseAsync(string sessionId, CancellationToken ct)
    {
        using var conn = _db.OpenConnection();
        await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM whatsapp_sessions WHERE session_id = @sessionId AND user_id = @userId;",
            new { sessionId, userId = _user.UserId },
            cancellationToken: ct));
    }

    private async Task<bool> IsOwnedAsync(Microsoft.Data.Sqlite.SqliteConnection conn, string sessionId, CancellationToken ct) =>
        await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT COUNT(*) FROM whatsapp_sessions WHERE session_id = @sessionId AND user_id = @userId;",
            new { sessionId, userId = _user.UserId },
            cancellationToken: ct)) > 0;

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex SessionIdRegex();
}
