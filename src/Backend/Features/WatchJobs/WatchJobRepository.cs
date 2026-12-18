using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.WatchJobs;

/// <summary>
/// CRUD auf <c>watch_jobs</c>, user-getrennt über <see cref="IUserContext"/>
/// (Vorbild: <c>SuggestionRepository</c>). JSON-Spalten (Spec/Schedule/Notify/Budget)
/// werden mit denselben CamelCase-<see cref="JsonOpts"/> serialisiert. Zeitstempel legt der
/// Datenbank-Kontext einheitlich in UTC ab, damit der Vergleich in <see cref="ListDueAsync"/>
/// über <c>next_due_at</c> zuverlässig ist.
/// </summary>
public sealed class WatchJobRepository
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly AppDb _db;
    private readonly IUserContext _user;

    public WatchJobRepository(AppDb db, IUserContext user)
    {
        _db = db;
        _user = user;
    }

    public async Task<WatchJob> InsertAsync(
        string title,
        string goal,
        WatchJobKind kind,
        WatchJobSpec spec,
        WatchJobSchedule schedule,
        WatchJobNotify notify,
        WatchJobBudget budget,
        DateTimeOffset nextDueAt,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var row = new WatchJobRow
        {
            UserId = _user.UserId,
            Title = title,
            Goal = goal,
            Kind = kind.ToWire(),
            SpecJson = JsonSerializer.Serialize(spec, JsonOpts),
            ScheduleJson = JsonSerializer.Serialize(schedule, JsonOpts),
            NotifyJson = JsonSerializer.Serialize(notify, JsonOpts),
            BudgetJson = JsonSerializer.Serialize(budget, JsonOpts),
            Status = WatchJobStatus.Active.ToWire(),
            NextDueAt = nextDueAt,
            CreatedAt = now,
        };
        db.WatchJobs.Add(row);
        await db.SaveChangesAsync(ct);

        return new WatchJob(
            Id: row.Id,
            Title: title,
            Goal: goal,
            Kind: kind,
            Spec: spec,
            Schedule: schedule,
            Notify: notify,
            Budget: budget,
            Status: WatchJobStatus.Active,
            LastCheckedAt: null,
            NextDueAt: nextDueAt,
            CheckCount: 0,
            ConsecutiveErrors: 0,
            LastResultJson: null,
            FiredHash: null,
            CreatedAt: now);
    }

    public async Task<IReadOnlyList<WatchJob>> ListActiveByUserAsync(CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.WatchJobs.AsNoTracking()
            .Where(j => j.UserId == userId && (j.Status == "active" || j.Status == "paused"))
            .OrderByDescending(j => j.Id)
            .ToListAsync(ct);
        return rows.Select(MapToDomain).ToList();
    }

    /// <summary>Alle Jobs des Users (alle Status), neueste zuerst — Grundlage der Watcher-UI.</summary>
    public async Task<IReadOnlyList<WatchJob>> ListByUserAsync(int limit, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.WatchJobs.AsNoTracking()
            .Where(j => j.UserId == userId)
            .OrderByDescending(j => j.CreatedAt).ThenByDescending(j => j.Id)
            .Take(limit)
            .ToListAsync(ct);
        return rows.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlyList<WatchJob>> ListDueAsync(DateTimeOffset now, int limit, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.WatchJobs.AsNoTracking()
            .Where(j => j.UserId == userId && j.Status == "active" && j.NextDueAt <= now)
            .OrderBy(j => j.NextDueAt)
            .Take(limit)
            .ToListAsync(ct);
        return rows.Select(MapToDomain).ToList();
    }

    public async Task UpdateAfterCheckAsync(
        long id,
        DateTimeOffset nextDueAt,
        DateTimeOffset lastCheckedAt,
        int checkCount,
        int consecutiveErrors,
        string? lastResultJson,
        CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        await db.WatchJobs.Where(j => j.Id == id && j.UserId == userId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.NextDueAt, nextDueAt)
                .SetProperty(j => j.LastCheckedAt, (DateTimeOffset?)lastCheckedAt)
                .SetProperty(j => j.CheckCount, checkCount)
                .SetProperty(j => j.ConsecutiveErrors, consecutiveErrors)
                .SetProperty(j => j.LastResultJson, lastResultJson), ct);
    }

    /// <summary>
    /// Schreibt das Ergebnis eines Scheduler-Checks (Status + optional firedHash + Buchhaltung)
    /// in <b>einer</b> Anweisung — atomar, damit ein Crash nicht halb aktualisierte Jobs hinterlässt.
    /// </summary>
    public async Task ApplyCheckOutcomeAsync(
        long id,
        WatchJobStatus status,
        string? firedHash,
        DateTimeOffset nextDueAt,
        DateTimeOffset lastCheckedAt,
        int checkCount,
        int consecutiveErrors,
        string? lastResultJson,
        CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var wire = status.ToWire();
        await db.WatchJobs.Where(j => j.Id == id && j.UserId == userId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, wire)
                .SetProperty(j => j.FiredHash, j => firedHash ?? j.FiredHash)
                .SetProperty(j => j.NextDueAt, nextDueAt)
                .SetProperty(j => j.LastCheckedAt, (DateTimeOffset?)lastCheckedAt)
                .SetProperty(j => j.CheckCount, checkCount)
                .SetProperty(j => j.ConsecutiveErrors, consecutiveErrors)
                .SetProperty(j => j.LastResultJson, lastResultJson), ct);
    }

    /// <summary>
    /// Setzt den Status eines Jobs. Optional auf gültige Ausgangszustände beschränkt
    /// (<paramref name="allowedFrom"/>) — verhindert z.B. dass <c>resume</c> einen bereits
    /// <c>completed</c>/<c>failed</c>/<c>expired</c> Job wiederbelebt und so den
    /// <c>MaxActivePerUser</c>-Deckel umgeht. Ohne <paramref name="allowedFrom"/> (null)
    /// unverändertes Verhalten — u.a. für Testaufbau, der einen Status erzwingt.
    /// </summary>
    public async Task<bool> SetStatusAsync(
        long id,
        WatchJobStatus status,
        string? firedHash,
        CancellationToken ct,
        IReadOnlyCollection<WatchJobStatus>? allowedFrom = null)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var wire = status.ToWire();
        var query = db.WatchJobs.Where(j => j.Id == id && j.UserId == userId);
        if (allowedFrom is not null)
        {
            var allowed = allowedFrom.Select(s => s.ToWire()).ToList();
            query = query.Where(j => allowed.Contains(j.Status));
        }
        return await query.ExecuteUpdateAsync(s => s
            .SetProperty(j => j.Status, wire)
            .SetProperty(j => j.FiredHash, j => firedHash ?? j.FiredHash), ct) > 0;
    }

    private static WatchJob MapToDomain(WatchJobRow r) => new(
        Id: r.Id,
        Title: r.Title,
        Goal: r.Goal,
        Kind: WatchJobKindExtensions.ParseWire(r.Kind),
        Spec: JsonSerializer.Deserialize<WatchJobSpec>(r.SpecJson, JsonOpts)!,
        Schedule: JsonSerializer.Deserialize<WatchJobSchedule>(r.ScheduleJson, JsonOpts)!,
        Notify: JsonSerializer.Deserialize<WatchJobNotify>(r.NotifyJson, JsonOpts)!,
        Budget: JsonSerializer.Deserialize<WatchJobBudget>(r.BudgetJson, JsonOpts)!,
        Status: WatchJobStatusExtensions.ParseWire(r.Status),
        LastCheckedAt: r.LastCheckedAt,
        NextDueAt: r.NextDueAt,
        CheckCount: r.CheckCount,
        ConsecutiveErrors: r.ConsecutiveErrors,
        LastResultJson: r.LastResultJson,
        FiredHash: r.FiredHash,
        CreatedAt: r.CreatedAt);
}
