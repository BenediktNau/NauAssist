using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Notifications;

/// <summary>Worüber der Nutzer benachrichtigt werden möchte.</summary>
/// <param name="Mail">Neue Mails: <see cref="MailOff"/>, <see cref="MailPersonal"/> oder <see cref="MailAll"/>.</param>
/// <param name="EventMinutes">Vorlauf der Terminerinnerung; null = keine.</param>
/// <param name="AllDayEvents">Ganztägige Termine am Vorabend melden.</param>
/// <param name="Pushover">Zusätzlich über Pushover. Aus, solange nicht gewünscht: Betreff und Absender gehen dann an einen Dritten.</param>
public sealed record NotificationPreferences(
    string Mail = NotificationPreferences.MailPersonal,
    int? EventMinutes = 15,
    bool AllDayEvents = true,
    bool Pushover = false)
{
    public const string MailOff = "off";
    public const string MailPersonal = "personal";
    public const string MailAll = "all";

    public static readonly IReadOnlyList<int> AllowedMinutes = [5, 10, 15, 30, 60, 120];

    public bool IsValid =>
        Mail is MailOff or MailPersonal or MailAll
        && (EventMinutes is not { } minutes || AllowedMinutes.Contains(minutes));
}

public sealed class NotificationPreferencesRepository
{
    private const string Key = "notifications.preferences";

    private readonly AppDb _db;
    private readonly IUserContext _user;

    public NotificationPreferencesRepository(AppDb db, IUserContext user)
    {
        _db = db;
        _user = user;
    }

    public async Task<NotificationPreferences> GetAsync(CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var json = await db.UserSettings.AsNoTracking()
            .Where(s => s.UserId == userId && s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return json is null ? new() : JsonSerializer.Deserialize<NotificationPreferences>(json) ?? new();
    }

    public async Task SetAsync(NotificationPreferences value, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var row = await db.UserSettings.FirstOrDefaultAsync(s => s.UserId == userId && s.Key == Key, ct);
        if (row is null) db.UserSettings.Add(row = new UserSettingRow { UserId = userId, Key = Key });
        row.Value = JsonSerializer.Serialize(value);
        await db.SaveChangesAsync(ct);
    }
}
