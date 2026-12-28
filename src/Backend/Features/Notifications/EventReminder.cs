using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.Calendar;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.WatchJobs.Notify;

namespace NauAssist.Backend.Features.Notifications;

/// <summary>
/// Erinnert vor Terminen (gewählter Vorlauf) und am Vorabend an ganztägige Termine. Jeder Termin
/// meldet sich je Beginn einmal: Wird er verschoben, kommt zur neuen Zeit eine neue Erinnerung.
/// </summary>
public sealed class EventReminder
{
    private const string CursorSource = "event-reminder";
    private const int AllDayHour = 18;
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RetryAfterError = TimeSpan.FromMinutes(10);

    private readonly ICalendarProvider _calendar;
    private readonly SourceCursorRepository _cursors;
    private readonly UserNotifier _notifier;
    private readonly IUserContext _user;
    private readonly IMemoryCache _cache;
    private readonly TimeZoneInfo _zone;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ILogger<EventReminder> _logger;

    public EventReminder(
        ICalendarProvider calendar,
        SourceCursorRepository cursors,
        UserNotifier notifier,
        IUserContext user,
        IMemoryCache cache,
        TimeZoneInfo zone,
        Func<DateTimeOffset> clock,
        ILogger<EventReminder> logger)
    {
        _calendar = calendar;
        _cursors = cursors;
        _notifier = notifier;
        _user = user;
        _cache = cache;
        _zone = zone;
        _clock = clock;
        _logger = logger;
    }

    public async Task RunAsync(NotificationPreferences preferences, CancellationToken ct)
    {
        var now = _clock();
        if (preferences.EventMinutes is null && !preferences.AllDayEvents) return;

        var cacheKey = $"event-reminder:{_user.UserId}";
        var cached = _cache.TryGetValue(cacheKey, out IReadOnlyList<CalendarEvent>? events);
        if (!cached) events = await LoadAsync(cacheKey, now, ct);
        if (!events!.Any(e => IsDue(e, preferences, now))) return;

        var sent = JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(
            await _cursors.GetAsync(CursorSource, null, ct) ?? "{}")!;
        if (events!.All(e => !IsDue(e, preferences, now) || sent.ContainsKey(Key(e)))) return;

        // Vor dem Klingeln noch einmal nachsehen: Der Termin kann gerade verschoben oder abgesagt worden sein.
        if (cached) events = await LoadAsync(cacheKey, now, ct);
        now = _clock();
        var due = events!.Where(e => IsDue(e, preferences, now) && !sent.ContainsKey(Key(e))).DistinctBy(Key).ToList();
        if (due.Count == 0) return;

        foreach (var ev in due) sent[Key(ev)] = ev.Start;
        await _cursors.SetAsync(CursorSource, null, JsonSerializer.Serialize(
            sent.Where(s => s.Value > now.AddDays(-1)).ToDictionary(s => s.Key, s => s.Value)), now, ct);

        foreach (var ev in due)
        {
            // Kalender und Push brauchen Zeit: Was inzwischen begonnen hat, kommt nicht mehr „in …“.
            now = _clock();
            if (ev.Start <= now) continue;
            await _notifier.SendAsync("event_reminder", new WatchNotification(
                ev.Title,
                Describe(ev, now),
                $"/?day={Local(ev.Start):yyyy-MM-dd}",
                $"event-{ev.Start.ToUnixTimeSeconds()}-{ev.Title}",
                ValidFor: ev.Start - now), preferences, ct);
        }
    }

    private async Task<IReadOnlyList<CalendarEvent>> LoadAsync(string cacheKey, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            // Bis übermorgen: morgen ganztägig und der längste Vorlauf liegen darin.
            return _cache.Set(cacheKey, await _calendar.GetEventsAsync(now, now.AddDays(2), ct), CacheFor);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Oft schlicht: kein Kalender verbunden.
            _logger.LogDebug(ex, "Termine für Erinnerungen (User {UserId}) nicht abrufbar.", _user.UserId);
            return _cache.Set<IReadOnlyList<CalendarEvent>>(cacheKey, [], RetryAfterError);
        }
    }

    private bool IsDue(CalendarEvent ev, NotificationPreferences preferences, DateTimeOffset now)
    {
        if (!ev.IsAllDay)
        {
            return preferences.EventMinutes is { } minutes && ev.Start > now && ev.Start <= now.AddMinutes(minutes);
        }
        var local = Local(now);
        return preferences.AllDayEvents && local.Hour >= AllDayHour && Local(ev.Start).Date == local.Date.AddDays(1);
    }

    private string Describe(CalendarEvent ev, DateTimeOffset now)
    {
        var minutes = (int)Math.Ceiling((ev.Start - now).TotalMinutes);
        var when = ev.IsAllDay
            ? "Morgen, ganztägig"
            : $"In {(minutes == 1 ? "einer Minute" : minutes % 60 == 0 ? (minutes == 60 ? "einer Stunde" : $"{minutes / 60} Stunden") : $"{minutes} Minuten")}, {Local(ev.Start):HH:mm} Uhr";
        return string.IsNullOrWhiteSpace(ev.Location) ? when : $"{when} · {ev.Location.Trim()}";
    }

    private DateTimeOffset Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, _zone);

    private static string Key(CalendarEvent ev) => $"{ev.Id}|{ev.Start.ToUnixTimeSeconds()}";
}
