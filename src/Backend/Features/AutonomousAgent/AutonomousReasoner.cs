using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Events;
using System.Text.Json;
using System.Globalization;
using Mediator;
using Microsoft.Extensions.Logging;
using NauAssist.Backend.Features.AutonomousAgent.Classification;
using NauAssist.Backend.Features.AutonomousAgent.Context;
using NauAssist.Backend.Features.AutonomousAgent.Push;
using NauAssist.Backend.Features.Calendar;
using NauAssist.Backend.Features.Calendar.GetCalendarRange;
using NauAssist.Backend.Features.Calendar.LookupFreeSlots;
using NauAssist.Backend.Features.Infrastructure.Time;
using NauAssist.Backend.Features.Rules;
using NauAssist.Backend.Features.Settings;

namespace NauAssist.Backend.Features.AutonomousAgent;

/// <summary>
/// Verarbeitet pro Tick die Rohsignale: Cheap-Filter → Classifier → Zusammenhang nachschlagen und
/// damit erneut einstufen → Slot-Suche → Suggestion.
/// Thread-Awareness: existiert für die gleiche Quelle+SourceRef eine offene Suggestion
/// (< 24 h), wird sie aktualisiert statt eine neue angelegt.
/// </summary>
public sealed class AutonomousReasoner
{
    private const int DefaultDurationMinutes = 60;
    private const double ConfidenceThreshold = 0.6;
    private static readonly TimeSpan ThreadWindow = TimeSpan.FromHours(24);
    private const int MaxSlotsPerSuggestion = 3;

    private readonly IntentClassifier _classifier;
    private readonly MessageContextFinder _context;
    private readonly IMediator _mediator;
    private readonly SuggestionRepository _suggestions;
    private readonly IAppSettingsRepository _settings;
    private readonly WebPushSender _pushSender;
    private readonly ClockContext _clockContext;
    private readonly TimeZoneInfo _zone;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ILogger<AutonomousReasoner> _logger;

    private readonly ProactiveEventBroker? _broker;
    private readonly IUserContext? _user;

    public AutonomousReasoner(
        IntentClassifier classifier,
        MessageContextFinder context,
        IMediator mediator,
        SuggestionRepository suggestions,
        IAppSettingsRepository settings,
        WebPushSender pushSender,
        ClockContext clockContext,
        TimeZoneInfo zone,
        Func<DateTimeOffset> clock,
        ILogger<AutonomousReasoner> logger,
        ProactiveEventBroker? broker = null,
        IUserContext? user = null)
    {
        _broker = broker;
        _user = user;
        _classifier = classifier;
        _context = context;
        _mediator = mediator;
        _suggestions = suggestions;
        _settings = settings;
        _pushSender = pushSender;
        _clockContext = clockContext;
        _zone = zone;
        _clock = clock;
        _logger = logger;
    }

    public sealed record Outcome(int Classified, int Created, int Updated, int PersonaUpdates);

    public async Task<Outcome> ProcessAsync(IReadOnlyList<RawSignal> signals, CancellationToken ct)
    {
        var classified = 0;
        var created = 0;
        var updated = 0;
        var personaUpdates = 0;

        if (signals.Count == 0) return new Outcome(0, 0, 0, 0);

        var persona = await _settings.GetUserPersonaAsync(ct);

        foreach (var signal in signals)
        {
            if (!CheapPreFilter.LooksLikeSchedulingIntent(signal.Text))
            {
                continue;
            }

            ClassificationResult? result;
            try
            {
                result = await _classifier.ClassifyAsync(signal, persona, ct);
                classified++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Classifier-Fehler für Signal aus {Source}/{Ref}.", signal.Source, signal.SourceRef);
                continue;
            }

            if (result is null) continue;

            // Persona-Update darf auch bei intent=none stattfinden (Stil-/Interessen-Lernen).
            if (!string.IsNullOrWhiteSpace(result.PersonaUpdate))
            {
                try
                {
                    await _settings.SetUserPersonaAsync(result.PersonaUpdate, ct);
                    persona = await _settings.GetUserPersonaAsync(ct);
                    personaUpdates++;
                    _logger.LogInformation("Persona-Memory aktualisiert ({Length} Zeichen).", persona.Length);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Persona-Update konnte nicht gespeichert werden.");
                }
            }

            if (result.Confidence < ConfidenceThreshold) continue;

            CalendarEvent? related = null;
            if (result.Intent == Intents.ScheduleRequest)
            {
                (result, related) = await ReconsiderAsync(signal, result, persona, ct);
                if (result.Confidence < ConfidenceThreshold) continue;
            }

            try
            {
                bool? didCreate = result.Intent switch
                {
                    Intents.ScheduleRequest => await CreateOrUpdateSuggestionAsync(signal, result, related, ct),
                    Intents.EventConfirmation => await CreateOrUpdateEventSuggestionAsync(signal, result, ct),
                    _ => null,
                };
                if (didCreate == true) created++;
                else if (didCreate == false) updated++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Suggestion-Erstellung fehlgeschlagen für {Source}/{Ref}.", signal.Source, signal.SourceRef);
            }
        }

        return new Outcome(classified, created, updated, personaUpdates);
    }

    /// <summary>
    /// Zweiter Blick auf eine Anfrage, jetzt mit Kalender, Chatverlauf und Mails: Oft steht der Anlass schon
    /// fest, und geratene Zeiten wären Unsinn. Klappt das nicht, gilt die erste Einstufung.
    /// </summary>
    private async Task<(ClassificationResult Result, CalendarEvent? Related)> ReconsiderAsync(
        RawSignal signal, ClassificationResult first, string persona, CancellationToken ct)
    {
        try
        {
            if (await _context.FindAsync(signal, first.SearchTerms ?? [], ct) is not { } context) return (first, null);
            if (await _classifier.ClassifyAsync(signal, persona, ct, context.Text) is not { } second) return (first, null);
            // Nur ein Termin, der wirklich im Kalender steht, darf genannt werden.
            return (second, context.Events.GetValueOrDefault(second.RelatedEvent?.Trim().ToUpperInvariant() ?? ""));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Zusammenhang für {Source}/{Ref} nicht ermittelt.", signal.Source, signal.SourceRef);
            return (first, null);
        }
    }

    /// <summary>Liefert true wenn eine neue Suggestion angelegt wurde, false wenn eine bestehende aktualisiert wurde.</summary>
    private async Task<bool> CreateOrUpdateSuggestionAsync(
        RawSignal signal,
        ClassificationResult cls,
        CalendarEvent? related,
        CancellationToken ct)
    {
        IReadOnlyList<SuggestionSlot> slots = [];
        if (cls.NeedsSlots && related is null)
        {
            slots = await FindSlotsAsync(cls, ct);
            if (slots.Count == 0) return false;
        }

        // Ohne Zeitvorschläge bleibt der Platzhalter sonst im Text stehen.
        var draft = slots.Count > 0
            ? cls.DraftReply ?? "Hey, [SLOT] passt mir gut."
            : cls.DraftReply is { } text && !text.Contains("[SLOT]") ? text : string.Empty;
        var metadata = WithContext(signal.Metadata, cls, related);
        var now2 = _clock();

        var existing = await _suggestions.FindOpenByThreadAsync(
            signal.Source, signal.SourceRef, now2 - ThreadWindow, ct);

        if (existing is not null && existing.Intent == cls.Intent)
        {
            // Thread-Update: ersetze Slots + Draft, aktualisiere updated_at.
            await _suggestions.UpdateContentAsync(
                existing.Id,
                topic: cls.Topic ?? existing.Topic,
                requester: cls.Requester ?? existing.Requester,
                quotedText: TruncateQuote(signal.Text),
                slots: slots,
                draftReply: draft,
                replyMetadata: metadata,
                now: now2,
                ct: ct);
            _logger.LogInformation("Suggestion {Id} im Thread {Source}/{Ref} aktualisiert.",
                existing.Id, signal.Source, signal.SourceRef);
            return false;
        }

        var created = await _suggestions.InsertAsync(
            source: signal.Source,
            sourceRef: signal.SourceRef,
            intent: cls.Intent,
            topic: cls.Topic,
            requester: cls.Requester ?? signal.Sender,
            quotedText: TruncateQuote(signal.Text),
            slots: slots,
            draftReply: draft,
            replyMetadata: metadata,
            now: now2,
            ct: ct);
        _logger.LogInformation("Neue Suggestion {Id} aus {Source}/{Ref}: \"{Topic}\".",
            created.Id, signal.Source, signal.SourceRef, cls.Topic);

        // Push nur bei *neuer* Suggestion — Thread-Updates pingen nicht erneut.
        await TryPushAsync(created, ct);
        return true;
    }

    private async Task<IReadOnlyList<SuggestionSlot>> FindSlotsAsync(ClassificationResult cls, CancellationToken ct)
    {
        var (from, to) = MapDateHint(cls.DateHint, _clockContext.Build());

        // Slot-Suche darf nicht in der Vergangenheit starten, und niemand verabredet sich für 16:41 Uhr.
        var earliest = NextHalfHour(_clock());
        if (from < earliest) from = earliest;
        if (to <= from)
        {
            _logger.LogDebug("Date-Hint '{Hint}' ergibt leeren Zeitraum — übersprungen.", cls.DateHint);
            return [];
        }

        var duration = cls.DurationMinutes is > 0 ? cls.DurationMinutes.Value : DefaultDurationMinutes;
        var response = await _mediator.Send(
            new LookupFreeSlotsRequest(from, to, duration, MapTimeOfDay(cls.TimeOfDay, cls.DateHint, duration)), ct);
        var slots = PickSpreadSlots(response.Annotations, MaxSlotsPerSuggestion);
        if (slots.Count == 0)
        {
            _logger.LogInformation(
                "Keine freien Slots im Bereich {From:o}…{To:o} ({Duration} min) — keine Suggestion erstellt.",
                from, to, duration);
        }
        return slots;
    }

    private static DateTimeOffset NextHalfHour(DateTimeOffset at)
    {
        var step = TimeSpan.FromMinutes(30).Ticks;
        return new DateTimeOffset((at.Ticks + step - 1) / step * step, at.Offset);
    }

    /// <summary>null = in den Arbeitszeiten suchen. Abends und am Wochenende lägen die sonst immer daneben.</summary>
    internal static DayWindow? MapTimeOfDay(string? timeOfDay, string? dateHint, int durationMinutes)
    {
        switch (timeOfDay?.Trim().ToLowerInvariant())
        {
            case "morning": return new(new(8, 0), new(12, 0));
            case "noon": return new(new(12, 0), new(14, 0));
            case "afternoon": return new(new(14, 0), new(18, 0));
            case "evening": return new(new(18, 0), new(23, 0));
        }
        if (TimeOnly.TryParseExact(timeOfDay?.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
        {
            var end = at.AddMinutes(durationMinutes, out var wrapped);
            return new(at, wrapped > 0 ? new TimeOnly(23, 59) : end);
        }
        return dateHint?.Trim().ToLowerInvariant() is "this_weekend" or "next_weekend" ? new(new(10, 0), new(20, 0)) : null;
    }

    public const string RelatedTitleKey = "relatedEventTitle";
    public const string RelatedWhenKey = "relatedEventWhen";
    public const string RelatedStartKey = "relatedEventStart";
    public const string ContextNoteKey = "contextNote";

    private IReadOnlyDictionary<string, string>? WithContext(
        IReadOnlyDictionary<string, string>? metadata, ClassificationResult cls, CalendarEvent? related)
    {
        if (related is null && cls.ContextNote is null) return metadata;
        var result = metadata is null ? new Dictionary<string, string>() : new Dictionary<string, string>(metadata);
        if (related is not null)
        {
            result[RelatedTitleKey] = related.Title;
            result[RelatedWhenKey] = MessageContextFinder.When(related, _zone);
            result[RelatedStartKey] = related.Start.ToString("o", CultureInfo.InvariantCulture);
        }
        if (cls.ContextNote is { } note) result[ContextNoteKey] = TruncateQuote(note);
        return result;
    }

    /// <summary>Schlüssel im <c>ReplyMetadata</c> einer Termin-Empfehlung: Ort des Termins.</summary>
    public const string EventLocationKey = "eventLocation";

    /// <summary>
    /// Fester Termin aus einer Nachricht (Reservierung, Buchung, Einladung): Empfehlung mit genau
    /// einem Slot — der User trägt ihn mit einem Klick ein. Liefert true = neu, false = aktualisiert,
    /// null = nichts angelegt (Zeit fehlt/vergangen oder Termin steht schon im Kalender).
    /// </summary>
    private async Task<bool?> CreateOrUpdateEventSuggestionAsync(
        RawSignal signal,
        ClassificationResult cls,
        CancellationToken ct)
    {
        var now = _clock();
        var start = ParseEventTime(cls.EventStart, _zone);
        if (start is null || start.Value <= now)
        {
            _logger.LogDebug("Termin-Bestätigung ohne gültige/zukünftige Zeit ('{Start}') — übersprungen.", cls.EventStart);
            return null;
        }

        var end = ParseEventTime(cls.EventEnd, _zone);
        if (end is null || end.Value <= start.Value)
        {
            var duration = cls.DurationMinutes is > 0 ? cls.DurationMinutes.Value : DefaultDurationMinutes;
            end = start.Value.AddMinutes(duration);
        }

        if (await IsAlreadyInCalendarAsync(start.Value, end.Value, ct))
        {
            _logger.LogInformation("Termin {Start:o} steht schon im Kalender — keine Empfehlung.", start.Value);
            return null;
        }

        var topic = string.IsNullOrWhiteSpace(cls.Topic) ? "Termin" : cls.Topic.Trim();
        var slots = new[] { new SuggestionSlot(start.Value, end.Value, null) };

        var metadata = signal.Metadata is null
            ? new Dictionary<string, string>()
            : new Dictionary<string, string>(signal.Metadata);
        if (!string.IsNullOrWhiteSpace(cls.EventLocation))
        {
            metadata[EventLocationKey] = cls.EventLocation.Trim();
        }

        var existing = await _suggestions.FindOpenByThreadAsync(
            signal.Source, signal.SourceRef, now - ThreadWindow, ct);
        // Nur dieselbe Buchung aktualisieren (gleicher Beginn) — eine zweite Reservierung
        // desselben Absenders bekommt eine eigene Empfehlung.
        if (existing is not null
            && existing.Intent == Intents.EventConfirmation
            && existing.Slots.Count > 0
            && existing.Slots[0].Start == start.Value)
        {
            await _suggestions.UpdateContentAsync(
                existing.Id,
                topic: topic,
                requester: cls.Requester ?? existing.Requester,
                quotedText: TruncateQuote(signal.Text),
                slots: slots,
                draftReply: string.Empty,
                replyMetadata: metadata,
                now: now,
                ct: ct);
            return false;
        }

        var created = await _suggestions.InsertAsync(
            source: signal.Source,
            sourceRef: signal.SourceRef,
            intent: Intents.EventConfirmation,
            topic: topic,
            requester: cls.Requester ?? signal.Sender,
            quotedText: TruncateQuote(signal.Text),
            slots: slots,
            draftReply: string.Empty,
            replyMetadata: metadata,
            now: now,
            ct: ct);
        _logger.LogInformation("Neue Termin-Empfehlung {Id} aus {Source}/{Ref}: \"{Topic}\" am {Start:o}.",
            created.Id, signal.Source, signal.SourceRef, topic, start.Value);

        await TryPushAsync(created, ct);
        return true;
    }

    /// <summary>true, wenn im Kalender schon ein Termin mit demselben Beginn steht.</summary>
    private async Task<bool> IsAlreadyInCalendarAsync(DateTimeOffset start, DateTimeOffset end, CancellationToken ct)
    {
        try
        {
            var range = await _mediator.Send(new GetCalendarRangeRequest(start.AddMinutes(-1), end), ct);
            return range.Events.Any(e => (e.Start - start).Duration() <= TimeSpan.FromMinutes(1));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Kalender nicht erreichbar: lieber einmal zu viel vorschlagen als gar nicht.
            _logger.LogDebug(ex, "Kalender-Abgleich für Termin-Empfehlung fehlgeschlagen.");
            return false;
        }
    }

    /// <summary>
    /// Liest eine Zeitangabe des Klassifizierers. Ohne Offset gilt sie als Ortszeit in <paramref name="zone"/>.
    /// </summary>
    internal static DateTimeOffset? ParseEventTime(string? value, TimeZoneInfo zone)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();
        // Ohne Uhrzeit ist es kein fester Termin.
        if (!text.Contains('T') && !text.Contains(':')) return null;

        var hasOffset = text.EndsWith('Z')
            || System.Text.RegularExpressions.Regex.IsMatch(text, @"[+-]\d{2}:?\d{2}$");
        if (hasOffset)
        {
            return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var withOffset)
                ? withOffset
                : null;
        }

        if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) return null;
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    private async Task TryPushAsync(Suggestion s, CancellationToken ct)
    {
        // Offene App: Vorschlag sofort als Benachrichtigung zeigen (Web-Push ist für die geschlossene).
        if (_user is not null) _broker?.Publish(_user.UserId, new ProactiveEvent("suggestion_created", JsonSerializer.Serialize(new { id = s.Id })));

        try
        {
            var isEvent = s.Intent == Intents.EventConfirmation && s.Slots.Count > 0;
            var title = isEvent
                ? "Termin erkannt – eintragen?"
                : string.IsNullOrEmpty(s.Requester)
                    ? "Neue Anfrage"
                    : $"Anfrage von {s.Requester}";
            var body = isEvent
                ? $"{s.Topic} · {TimeZoneInfo.ConvertTime(s.Slots[0].Start, _zone).ToString("ddd, d.M. HH:mm", CultureInfo.GetCultureInfo("de-DE"))} Uhr"
                : s.Topic ?? TruncateQuote(s.QuotedText ?? "");
            await _pushSender.BroadcastAsync(
                new PushNotificationPayload(
                    Title: title,
                    Body: body,
                    Url: $"/?suggestion={s.Id}",
                    Tag: $"suggestion-{s.Id}"),
                ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Push-Broadcast für Suggestion {Id} fehlgeschlagen.", s.Id);
        }
    }

    /// <summary>Wählt bis zu N Slots, jeweils einen pro Tag, zuerst die "Passes", dann "SoftViolation" falls nicht genug.</summary>
    private static IReadOnlyList<SuggestionSlot> PickSpreadSlots(IReadOnlyList<SlotAnnotation> annotations, int max)
    {
        var byDay = new Dictionary<DateOnly, SlotAnnotation>();
        // Erst Passes — wenn ein Tag noch leer ist, eintragen.
        foreach (var a in annotations.Where(a => a.Status == AnnotationStatus.Passes))
        {
            var day = DateOnly.FromDateTime(a.Slot.Start.LocalDateTime);
            byDay.TryAdd(day, a);
        }
        // Falls noch Plätze frei — Soft-Violations als Fallback.
        if (byDay.Count < max)
        {
            foreach (var a in annotations.Where(a => a.Status == AnnotationStatus.SoftViolation))
            {
                var day = DateOnly.FromDateTime(a.Slot.Start.LocalDateTime);
                if (byDay.ContainsKey(day)) continue;
                byDay[day] = a;
                if (byDay.Count >= max) break;
            }
        }

        return byDay
            .OrderBy(kv => kv.Key)
            .Take(max)
            .Select(kv => new SuggestionSlot(
                Start: kv.Value.Slot.Start,
                End: kv.Value.Slot.End,
                Note: kv.Value.Status == AnnotationStatus.SoftViolation && kv.Value.ViolatedBy is not null
                    ? $"Achtung: {kv.Value.ViolatedBy.Text}"
                    : null))
            .ToList();
    }

    private (DateTimeOffset From, DateTimeOffset To) MapDateHint(string? hint, TimeSnapshot snap)
    {
        DateTimeOffset Day(DateOnly d)
        {
            var dt = d.ToDateTime(TimeOnly.MinValue);
            return new DateTimeOffset(dt, _zone.GetUtcOffset(dt));
        }

        var defaultFrom = Day(snap.Today);
        var defaultTo = defaultFrom.AddDays(7);

        if (string.IsNullOrWhiteSpace(hint)) return (defaultFrom, defaultTo);

        switch (hint.ToLowerInvariant())
        {
            case "today":
                return (Day(snap.Today), Day(snap.Today).AddDays(1));
            case "tomorrow":
                return (Day(snap.Tomorrow), Day(snap.Tomorrow).AddDays(1));
            case "this_week":
                return (Day(snap.ThisWeek.Start), Day(snap.ThisWeek.End).AddDays(1));
            case "next_week":
                return (Day(snap.NextWeek.Start), Day(snap.NextWeek.End).AddDays(1));
            case "this_weekend":
                return (Day(snap.ThisWeekend.Start), Day(snap.ThisWeekend.End).AddDays(1));
            case "next_weekend":
                return (Day(snap.NextWeekend.Start), Day(snap.NextWeekend.End).AddDays(1));
        }

        var rangeParts = hint.Split('/');
        if (rangeParts.Length == 2
            && DateOnly.TryParse(rangeParts[0], out var rangeStart)
            && DateOnly.TryParse(rangeParts[1], out var rangeEnd)
            && rangeEnd >= rangeStart)
        {
            return (Day(rangeStart), Day(rangeEnd).AddDays(1));
        }

        if (DateOnly.TryParse(hint, out var single))
        {
            return (Day(single), Day(single).AddDays(1));
        }

        return (defaultFrom, defaultTo);
    }

    private static string TruncateQuote(string text)
    {
        const int Max = 280;
        return text.Length <= Max ? text : text[..Max] + "…";
    }
}
