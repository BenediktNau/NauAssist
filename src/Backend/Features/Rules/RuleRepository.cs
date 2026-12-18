using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Rules;

public sealed class RuleRepository
{
    private readonly AppDb _db;
    private readonly IUserContext _user;

    /// <param name="user">User-Scope; <c>null</c> (nur Unit-Tests) = Default-User.</param>
    public RuleRepository(AppDb db, IUserContext? user = null)
    {
        _db = db;
        _user = user ?? new UserContextHolder();
    }

    public async Task<Rule> AddAsync(Rule draft, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var row = new RuleRow
        {
            UserId = _user.UserId,
            Text = draft.Text,
            DaysOfWeek = (int)draft.DaysOfWeek,
            TimeRangeStart = draft.TimeRangeStart?.ToString("HH:mm"),
            TimeRangeEnd = draft.TimeRangeEnd?.ToString("HH:mm"),
            Hardness = draft.Hardness.ToString().ToLowerInvariant(),
            CreatedAt = draft.CreatedAt,
        };
        db.Rules.Add(row);
        await db.SaveChangesAsync(ct);
        return draft with { Id = row.Id };
    }

    public async Task<IReadOnlyList<Rule>> ListAllAsync(CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.Rules.AsNoTracking().Where(r => r.UserId == userId).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(ct);
        return rows.Select(MapToDomain).ToList();
    }

    public async Task<bool> DeleteAsync(long id, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        return await db.Rules.Where(r => r.Id == id && r.UserId == userId).ExecuteDeleteAsync(ct) > 0;
    }

    private static Rule MapToDomain(RuleRow row) => new(
        Id: row.Id,
        Text: row.Text,
        DaysOfWeek: (DayOfWeekFlags)row.DaysOfWeek,
        TimeRangeStart: ParseTime(row.TimeRangeStart),
        TimeRangeEnd: ParseTime(row.TimeRangeEnd),
        Hardness: Enum.Parse<RuleHardness>(row.Hardness, ignoreCase: true),
        CreatedAt: row.CreatedAt);

    private static TimeOnly? ParseTime(string? value) =>
        string.IsNullOrEmpty(value) ? null : TimeOnly.Parse(value);
}
