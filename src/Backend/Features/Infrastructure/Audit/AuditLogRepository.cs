using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Infrastructure.Audit;

public sealed class AuditLogRepository
{
    private readonly AppDb _db;
    private readonly IUserContext _user;

    public AuditLogRepository(AppDb db, IUserContext user)
    {
        _db = db;
        _user = user;
    }

    public async Task<AuditEntry> AppendAsync(AuditEntry entry, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var row = new AuditLogRow
        {
            UserId = _user.UserId,
            TriggeringMessageId = entry.TriggeringMessageId,
            ToolName = entry.ToolName,
            ToolArgsJson = entry.ToolArgsJson,
            ResultJson = entry.ResultJson,
            ProviderEventId = entry.ProviderEventId,
            CreatedAt = entry.CreatedAt,
        };
        db.AuditLog.Add(row);
        await db.SaveChangesAsync(ct);
        return entry with { Id = row.Id };
    }

    public async Task<IReadOnlyList<AuditEntry>> GetByMessageIdAsync(long messageId, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.AuditLog.AsNoTracking()
            .Where(a => a.UserId == userId && a.TriggeringMessageId == messageId)
            .OrderBy(a => a.Id)
            .ToListAsync(ct);
        return rows.Select(r => new AuditEntry(
            r.Id, r.TriggeringMessageId, r.ToolName, r.ToolArgsJson, r.ResultJson, r.ProviderEventId, r.CreatedAt)).ToList();
    }

    public async Task<long> CountAsync(CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        return await db.AuditLog.LongCountAsync(a => a.UserId == userId, ct);
    }
}
