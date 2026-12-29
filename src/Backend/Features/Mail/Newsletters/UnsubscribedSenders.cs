using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Mail.Newsletters;

/// <param name="Reported">Der Nutzer weiß schon, dass trotzdem noch Mails kommen.</param>
public sealed record UnsubscribedSender(
    long AccountId, string Address, string Name, string Method, DateTimeOffset At, bool Reported = false)
{
    /// <summary>So lange dürfen nach dem Abbestellen noch Mails eintreffen.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromDays(3);

    public bool Matches(long accountId, string address) =>
        AccountId == accountId && Address.Equals(address, StringComparison.OrdinalIgnoreCase);

    public bool IgnoredBy(DateTimeOffset receivedAt) => receivedAt > At + Grace;
}

/// <summary>Was der Nutzer abbestellt hat, die neuesten zuerst.</summary>
public sealed class UnsubscribedSenders
{
    private const string Key = "mail.unsubscribed";
    private const int MaxEntries = 300;

    /// <summary>Die Liste ist ein einziger Eintrag: Änderungen nacheinander, sonst überschreiben sie sich.</summary>
    private static readonly SemaphoreSlim WriteLock = new(1, 1);

    private readonly AppDb _db;
    private readonly IUserContext _user;

    public UnsubscribedSenders(AppDb db, IUserContext user)
    {
        _db = db;
        _user = user;
    }

    public async Task<IReadOnlyList<UnsubscribedSender>> ListAsync(CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var json = await db.UserSettings.AsNoTracking()
            .Where(s => s.UserId == userId && s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return Parse(json);
    }

    public Task AddAsync(UnsubscribedSender sender, CancellationToken ct) => ChangeAsync(
        list => [sender, .. list.Where(s => !s.Matches(sender.AccountId, sender.Address)).Take(MaxEntries - 1)], ct);

    public Task MarkReportedAsync(UnsubscribedSender sender, CancellationToken ct) => ChangeAsync(
        list => list.Select(s => s == sender ? s with { Reported = true } : s).ToList(), ct);

    private async Task ChangeAsync(Func<List<UnsubscribedSender>, List<UnsubscribedSender>> change, CancellationToken ct)
    {
        await WriteLock.WaitAsync(ct);
        try
        {
            await using var db = _db.CreateContext();
            var userId = _user.UserId;
            var row = await db.UserSettings.FirstOrDefaultAsync(s => s.UserId == userId && s.Key == Key, ct);
            var next = change(Parse(row?.Value));
            if (row is null) db.UserSettings.Add(row = new UserSettingRow { UserId = userId, Key = Key });
            row.Value = JsonSerializer.Serialize(next);
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            WriteLock.Release();
        }
    }

    private static List<UnsubscribedSender> Parse(string? json) =>
        json is null ? [] : JsonSerializer.Deserialize<List<UnsubscribedSender>>(json) ?? [];
}
