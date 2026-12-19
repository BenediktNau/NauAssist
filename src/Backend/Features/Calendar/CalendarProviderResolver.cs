using NauAssist.Backend.Features.Settings;

namespace NauAssist.Backend.Features.Calendar;

/// <summary>
/// Leitet jeden Aufruf an den Kalender-Anbieter des aktuellen Nutzers weiter (Google oder CalDAV).
/// Die Wahl fällt pro Aufruf, nicht bei der DI-Auflösung – so stimmt sie auch dann, wenn der
/// Nutzer-Kontext erst nach dem Erzeugen des Scopes gesetzt wird (Scheduler).
/// </summary>
public sealed class CalendarProviderResolver : ICalendarProvider
{
    private readonly IAppSettingsRepository _settings;
    private readonly Lazy<ICalendarProvider> _google;
    private readonly Lazy<ICalendarProvider> _calDav;

    public CalendarProviderResolver(
        IAppSettingsRepository settings, Func<ICalendarProvider> google, Func<ICalendarProvider> calDav)
    {
        _settings = settings;
        _google = new Lazy<ICalendarProvider>(google);
        _calDav = new Lazy<ICalendarProvider>(calDav);
    }

    public async Task<IReadOnlyList<CalendarEvent>> GetEventsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        await (await CurrentAsync(ct)).GetEventsAsync(from, to, ct);

    public async Task<string> CreateEventAsync(NewEvent ev, CancellationToken ct) =>
        await (await CurrentAsync(ct)).CreateEventAsync(ev, ct);

    public async Task DeleteEventAsync(string eventId, EventScope scope, CancellationToken ct) =>
        await (await CurrentAsync(ct)).DeleteEventAsync(eventId, scope, ct);

    public async Task UpdateEventAsync(string eventId, EventUpdate update, EventScope scope, CancellationToken ct) =>
        await (await CurrentAsync(ct)).UpdateEventAsync(eventId, update, scope, ct);

    private async Task<ICalendarProvider> CurrentAsync(CancellationToken ct) =>
        await _settings.GetCalendarProviderAsync(ct) == CalendarProviderKind.CalDav ? _calDav.Value : _google.Value;
}
