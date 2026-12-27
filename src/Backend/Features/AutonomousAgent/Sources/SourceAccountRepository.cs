using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;
using NauAssist.Backend.Features.Infrastructure.Security;

namespace NauAssist.Backend.Features.AutonomousAgent.Sources;

public sealed class SourceAccountRepository
{
    private static readonly JsonSerializerOptions JsonOpts = new();

    private readonly AppDb _db;
    private readonly IUserContext _user;
    private readonly ISecretProtector _secrets;

    /// <param name="secrets">
    /// Verschlüsselung der Credentials (IMAP-Passwort etc.). In der App immer per DI gesetzt;
    /// <c>null</c> (nur Unit-Tests) speichert unverschlüsselt.
    /// </param>
    public SourceAccountRepository(AppDb db, IUserContext user, ISecretProtector? secrets = null)
    {
        _db = db;
        _user = user;
        _secrets = secrets ?? SecretProtector.None;
    }

    public async Task<SourceAccount> AddAsync(
        string kind,
        string displayName,
        string credentialsJson,
        IReadOnlyList<string> allowlist,
        DateTimeOffset now,
        CancellationToken ct,
        bool allDirectChats = false,
        IReadOnlyList<string>? blocklist = null)
    {
        await using var db = _db.CreateContext();
        var row = new SourceAccountRow
        {
            UserId = _user.UserId,
            Kind = kind,
            DisplayName = displayName,
            CredentialsJson = _secrets.Protect(credentialsJson),
            AllowlistJson = JsonSerializer.Serialize(allowlist, JsonOpts),
            AllDirectChats = allDirectChats,
            BlocklistJson = blocklist is null ? null : JsonSerializer.Serialize(blocklist, JsonOpts),
            Enabled = true,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.SourceAccounts.Add(row);
        await db.SaveChangesAsync(ct);

        return new SourceAccount(
            Id: row.Id,
            Kind: kind,
            DisplayName: displayName,
            CredentialsJson: credentialsJson,
            Allowlist: allowlist,
            Enabled: true,
            CreatedAt: now,
            UpdatedAt: now,
            AllDirectChats: allDirectChats,
            Blocklist: blocklist);
    }

    public async Task<SourceAccount?> GetAsync(long id, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var row = await db.SourceAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId, ct);
        return row is null ? null : MapToDomain(row);
    }

    public async Task<IReadOnlyList<SourceAccount>> ListAsync(string? kind, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var query = db.SourceAccounts.AsNoTracking().Where(a => a.UserId == userId);
        if (kind is not null) query = query.Where(a => a.Kind == kind);
        var rows = await query.OrderBy(a => a.Id).ToListAsync(ct);
        return rows.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlyList<SourceAccount>> ListEnabledAsync(string kind, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.SourceAccounts.AsNoTracking()
            .Where(a => a.UserId == userId && a.Kind == kind && a.Enabled)
            .OrderBy(a => a.Id)
            .ToListAsync(ct);
        return rows.Select(MapToDomain).ToList();
    }

    public async Task<bool> UpdateAsync(
        long id,
        string? displayName,
        string? credentialsJson,
        IReadOnlyList<string>? allowlist,
        bool? enabled,
        DateTimeOffset now,
        CancellationToken ct,
        bool? allDirectChats = null,
        IReadOnlyList<string>? blocklist = null)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var row = await db.SourceAccounts.FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId, ct);
        if (row is null) return false;

        if (displayName is not null) row.DisplayName = displayName;
        if (credentialsJson is not null) row.CredentialsJson = _secrets.Protect(credentialsJson);
        if (allowlist is not null) row.AllowlistJson = JsonSerializer.Serialize(allowlist, JsonOpts);
        if (allDirectChats.HasValue) row.AllDirectChats = allDirectChats.Value;
        if (blocklist is not null) row.BlocklistJson = JsonSerializer.Serialize(blocklist, JsonOpts);
        if (enabled.HasValue) row.Enabled = enabled.Value;
        row.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Kennfarbe im Mail-Client (#rrggbb).</summary>
    public async Task SetColorAsync(long id, string color, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        await db.SourceAccounts.Where(a => a.Id == id && a.UserId == userId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Color, color)
                .SetProperty(a => a.UpdatedAt, now), ct);
    }

    public async Task<bool> DeleteAsync(long id, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        return await db.SourceAccounts.Where(a => a.Id == id && a.UserId == userId).ExecuteDeleteAsync(ct) > 0;
    }

    private SourceAccount MapToDomain(SourceAccountRow r)
    {
        return new SourceAccount(
            Id: r.Id,
            Kind: r.Kind,
            DisplayName: r.DisplayName,
            CredentialsJson: _secrets.Unprotect(r.CredentialsJson, fallback: "{}"),
            Allowlist: ParseList(r.AllowlistJson),
            Enabled: r.Enabled,
            CreatedAt: r.CreatedAt,
            UpdatedAt: r.UpdatedAt,
            Color: r.Color,
            AllDirectChats: r.AllDirectChats,
            Blocklist: ParseList(r.BlocklistJson));
    }

    private static string[] ParseList(string? json) =>
        string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<string[]>(json, JsonOpts) ?? [];
}
