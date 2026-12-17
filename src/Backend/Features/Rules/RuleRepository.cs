using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Rules;

public sealed class RuleRepository
{
    private readonly AppDb _db;

    public RuleRepository(AppDb db)
    {
        _db = db;
    }

    public async Task<Rule> AddAsync(Rule draft, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var row = new RuleRow
        {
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
        var rows = await db.Rules.AsNoTracking().OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(ct);
        return rows.Select(MapToDomain).ToList();
    }

    public async Task<bool> DeleteAsync(long id, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        return await db.Rules.Where(r => r.Id == id).ExecuteDeleteAsync(ct) > 0;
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
