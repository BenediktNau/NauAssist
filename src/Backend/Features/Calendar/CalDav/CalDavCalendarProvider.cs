using System.Globalization;
using Ical.Net;
using Ical.Net.DataTypes;
using Ical.Net.Serialization;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Calendar.Google;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Settings;
using ICalEvent = Ical.Net.CalendarComponents.CalendarEvent;

namespace NauAssist.Backend.Features.Calendar.CalDav;

/// <summary>
/// Kalender über CalDAV (z. B. Mailcow/SOGo). Serien löst Ical.Net auf (RRULE, EXDATE, Ausnahmen).
/// Event-IDs: Einzeltermin = Href der Ressource; Serien-Instanz = <c>href#RECURRENCE-ID</c>
/// (UTC <c>yyyyMMddTHHmmssZ</c> bzw. <c>yyyyMMdd</c> bei ganztägig).
/// </summary>
public sealed class CalDavCalendarProvider : ICalendarProvider
{
    // Termine, die vor dem Zeitraum beginnen und in ihn hineinreichen, sollen mitkommen.
    private static readonly TimeSpan Lookback = TimeSpan.FromDays(32);

    private readonly IAppSettingsRepository _settings;
    private readonly IHttpClientFactory _httpFactory;
    private readonly bool _authEnabled;
    private readonly NetworkOptions _network;
    private readonly TimeZoneInfo _zone;
    private readonly ILogger<CalDavCalendarProvider> _logger;

    public CalDavCalendarProvider(
        IAppSettingsRepository settings,
        IHttpClientFactory httpFactory,
        IOptions<AuthOptions> auth,
        IOptions<NetworkOptions> network,
        TimeZoneInfo zone,
        ILogger<CalDavCalendarProvider> logger)
    {
        _settings = settings;
        _httpFactory = httpFactory;
        _authEnabled = auth.Value.Enabled;
        _network = network.Value;
        _zone = zone;
        _logger = logger;
    }

    public async Task<IReadOnlyList<CalendarEvent>> GetEventsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var client = await ClientAsync(ct);
        var resources = await client.QueryAsync(from, to, ct);

        var result = new List<CalendarEvent>();
        foreach (var res in resources)
        {
            Ical.Net.Calendar? cal;
            try { cal = Ical.Net.Calendar.Load(res.CalendarData); }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "CalDAV-Ressource {Href} ist kein gültiges iCalendar – übersprungen.", res.Href);
                continue;
            }
            if (cal is null) continue;

            var start = new CalDateTime(from.UtcDateTime - Lookback, "UTC");
            foreach (var o in cal.GetOccurrences(start))
            {
                var evStart = ToDto(o.Period.StartTime);
                if (evStart >= to) break;
                if (o.Source is not ICalEvent ev) continue;
                var evEnd = o.Period.EffectiveEndTime is { } end ? ToDto(end) : evStart;
                if (evEnd <= from && evStart < from) continue;

                var isSeries = ev.RecurrenceRules.Count > 0 || ev.RecurrenceId is not null;
                var recurrenceKey = isSeries ? Key(ev.RecurrenceId ?? o.Period.StartTime) : null;
                result.Add(new CalendarEvent(
                    Id: EncodeId(res.Href, recurrenceKey),
                    Title: string.IsNullOrWhiteSpace(ev.Summary) ? "(ohne Titel)" : ev.Summary,
                    Start: evStart,
                    End: evEnd,
                    Description: ev.Description,
                    Location: ev.Location,
                    IsAllDay: !o.Period.StartTime.HasTime,
                    SeriesId: isSeries ? EncodeId(res.Href, null) : null));
            }
        }

        return result.OrderBy(e => e.Start).ToList();
    }

    public async Task<string> CreateEventAsync(NewEvent ev, CancellationToken ct)
    {
        var client = await ClientAsync(ct);
        var ical = new ICalEvent
        {
            Uid = Guid.NewGuid().ToString(),
            Summary = ev.Title,
            Description = ev.Description,
            Location = ev.Location,
        };
        SetTimes(ical, ev.Start, ev.End, ev.IsAllDay);

        var cal = new Ical.Net.Calendar();
        cal.Events.Add(ical);
        var href = await client.CreateAsync(Serialize(cal), ct);
        _logger.LogInformation("CalDAV-Termin {Href} angelegt (AllDay={AllDay}).", href, ev.IsAllDay);
        return EncodeId(href, null);
    }

    public async Task DeleteEventAsync(string eventId, EventScope scope, CancellationToken ct)
    {
        var (href, key) = SplitId(eventId);
        var client = await ClientAsync(ct);
        client.Resolve(href);

        if (key is null || scope == EventScope.Series)
        {
            var current = await client.GetAsync(href, ct) ?? throw new CalendarEventNotFoundException();
            await client.DeleteAsync(href, current.ETag, ct);
            return;
        }

        var (cal, etag) = await LoadAsync(client, href, ct);
        var master = Master(cal);
        RemoveOverrides(cal, key);
        if (master.RecurrenceRules.Count > 0)
        {
            master.ExceptionDates.Add(Parse(key, master));
        }
        await client.PutAsync(href, Serialize(cal), etag, ct);
    }

    public async Task UpdateEventAsync(string eventId, EventUpdate update, EventScope scope, CancellationToken ct)
    {
        var (href, key) = SplitId(eventId);
        var client = await ClientAsync(ct);
        client.Resolve(href);
        var (cal, etag) = await LoadAsync(client, href, ct);
        var master = Master(cal);

        ICalEvent target;
        if (key is null || scope == EventScope.Series)
        {
            target = master;
        }
        else
        {
            target = cal.Events.FirstOrDefault(e => e.RecurrenceId is not null && Key(e.RecurrenceId) == key)
                ?? AddOverride(cal, master, Parse(key, master));
        }

        Apply(target, update);
        await client.PutAsync(href, Serialize(cal), etag, ct);
    }

    private async Task<CalDavClient> ClientAsync(CancellationToken ct)
    {
        var settings = await _settings.GetCalDavAsync(ct)
            ?? throw new NotAuthenticatedException("Kein CalDAV-Kalender eingerichtet.");
        var http = _httpFactory.CreateClient(LlmHttp.ClientNameFor(settings.Url, _network, _authEnabled));
        http.Timeout = TimeSpan.FromSeconds(20);
        return new CalDavClient(http, settings);
    }

    private static async Task<(Ical.Net.Calendar Cal, string? ETag)> LoadAsync(CalDavClient client, string href, CancellationToken ct)
    {
        var res = await client.GetAsync(href, ct) ?? throw new CalendarEventNotFoundException();
        var cal = Ical.Net.Calendar.Load(res.CalendarData)
            ?? throw new InvalidOperationException("Termin ist kein gültiges iCalendar.");
        return (cal, res.ETag);
    }

    /// <summary>
    /// Entfernt Ausnahme-VEVENTs mit dieser RECURRENCE-ID. <c>Events.Remove</c> vergleicht über die UID
    /// (gleich für Master und Ausnahmen) und träfe den Master – daher per Referenz neu aufbauen.
    /// </summary>
    private void RemoveOverrides(Ical.Net.Calendar cal, string key)
    {
        var doomed = cal.Events.Where(e => e.RecurrenceId is not null && Key(e.RecurrenceId) == key).ToList();
        if (doomed.Count == 0) return;
        var keep = cal.Children.Where(c => !doomed.Any(d => ReferenceEquals(d, c))).ToList();
        foreach (var c in cal.Children.ToList()) cal.Children.Remove(c);
        foreach (var c in keep) cal.Children.Add(c);
    }

    private static ICalEvent Master(Ical.Net.Calendar cal) =>
        cal.Events.FirstOrDefault(e => e.RecurrenceId is null) ?? cal.Events.First();

    private static ICalEvent AddOverride(Ical.Net.Calendar cal, ICalEvent master, CalDateTime originalStart)
    {
        var ov = new ICalEvent
        {
            Uid = master.Uid,
            RecurrenceId = originalStart,
            DtStart = originalStart,
            DtEnd = originalStart.Add(master.EffectiveDuration),
            Summary = master.Summary,
            Description = master.Description,
            Location = master.Location,
        };
        cal.Events.Add(ov);
        return ov;
    }

    private void Apply(ICalEvent ev, EventUpdate update)
    {
        if (update.Title is not null) ev.Summary = update.Title;
        if (update.Description is not null) ev.Description = update.Description;
        if (update.Location is not null) ev.Location = update.Location;

        if (update.Start is null && update.End is null && update.IsAllDay is null) return;

        var currentStart = ToDto(ev.DtStart!);
        var currentEnd = ev.DtEnd is { } dtEnd ? ToDto(dtEnd) : currentStart + ev.EffectiveDuration.ToTimeSpanUnspecified();
        var allDay = update.IsAllDay ?? !ev.DtStart!.HasTime;
        SetTimes(ev, update.Start ?? currentStart, update.End ?? currentEnd, allDay);
    }

    private void SetTimes(ICalEvent ev, DateTimeOffset start, DateTimeOffset end, bool allDay)
    {
        ev.Duration = null;
        if (allDay)
        {
            var startDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, _zone).DateTime);
            var endDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(end, _zone).DateTime);
            if (endDate <= startDate) endDate = startDate.AddDays(1);
            ev.DtStart = new CalDateTime(startDate);
            ev.DtEnd = new CalDateTime(endDate);
        }
        else
        {
            ev.DtStart = new CalDateTime(TimeZoneInfo.ConvertTime(start, _zone).DateTime, _zone.Id);
            ev.DtEnd = new CalDateTime(TimeZoneInfo.ConvertTime(end, _zone).DateTime, _zone.Id);
        }
    }

    private DateTimeOffset ToDto(CalDateTime t)
    {
        if (!t.HasTime)
        {
            var local = t.Date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            return new DateTimeOffset(local, _zone.GetUtcOffset(local));
        }
        if (t.IsFloating)
        {
            // Floating (ohne TZID/Z) = „Ortszeit des Betrachters“ → App-Zeitzone, nicht UTC.
            var local = DateTime.SpecifyKind(t.Value, DateTimeKind.Unspecified);
            return new DateTimeOffset(local, _zone.GetUtcOffset(local));
        }
        return TimeZoneInfo.ConvertTime(new DateTimeOffset(t.AsUtc, TimeSpan.Zero), _zone);
    }

    private string Key(CalDateTime t) => t.HasTime
        ? ToDto(t).UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)
        : t.Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    /// <summary>Wandelt einen ID-Schlüssel zurück in ein Datum im Format des Masters (gleiche Zeitzone).</summary>
    private CalDateTime Parse(string key, ICalEvent master)
    {
        if (key.Length == 8)
        {
            return new CalDateTime(DateOnly.ParseExact(key, "yyyyMMdd", CultureInfo.InvariantCulture));
        }
        var utc = DateTime.SpecifyKind(
            DateTime.ParseExact(key, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture), DateTimeKind.Utc);
        if (master.DtStart is { IsFloating: true, HasTime: true })
        {
            var local = TimeZoneInfo.ConvertTimeFromUtc(utc, _zone);
            return new CalDateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, local.Second, null);
        }
        var value = new CalDateTime(utc, "UTC");
        var tz = master.DtStart?.TzId;
        return tz is not null && tz != "UTC" ? value.ToTimeZone(tz) : value;
    }

    /// <summary>
    /// Nach außen opake ID (base64url von <c>href#key</c>): ohne '/', '#', '%', damit sie in
    /// REST-Routen und Location-Headern unverändert durchgeht.
    /// </summary>
    public static string EncodeId(string href, string? key) =>
        System.Buffers.Text.Base64Url.EncodeToString(System.Text.Encoding.UTF8.GetBytes(key is null ? href : $"{href}#{key}"));

    public static string DecodeHref(string id) => SplitId(id).Href;

    private static (string Href, string? Key) SplitId(string eventId)
    {
        string raw;
        try
        {
            raw = System.Text.Encoding.UTF8.GetString(System.Buffers.Text.Base64Url.DecodeFromChars(eventId));
        }
        catch (FormatException)
        {
            throw new ArgumentException("Ungültige Termin-ID.");
        }
        var i = raw.LastIndexOf('#');
        return i < 0 ? (raw, null) : (raw[..i], raw[(i + 1)..]);
    }

    /// <summary>Serialisiert und ergänzt fehlende VTIMEZONE-Blöcke (RFC 5545: jede TZID braucht eine).</summary>
    private static string Serialize(Ical.Net.Calendar cal)
    {
        var used = cal.Events
            .SelectMany(e => new[] { e.DtStart, e.DtEnd, e.RecurrenceId })
            .Concat(cal.Events.SelectMany(e => e.ExceptionDates.GetAllDates()))
            .Select(t => t?.TzId)
            .Where(tz => tz is not null && tz != "UTC")
            .Distinct()
            .ToList();
        foreach (var tz in used)
        {
            if (cal.TimeZones.All(z => z.TzId != tz)) cal.AddTimeZone(tz!);
        }
        return new CalendarSerializer().SerializeToString(cal)!;
    }
}
