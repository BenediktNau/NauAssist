namespace NauAssist.Backend.Features.AutonomousAgent.Classification;

public sealed record ClassificationResult(
    string Intent,
    string? Topic,
    string? Requester,
    string? DateHint,
    int? DurationMinutes,
    string? DraftReply,
    double Confidence,
    string? PersonaUpdate,
    // Nur bei event_confirmation: Beginn als lokale ISO-Zeit ("YYYY-MM-DDTHH:mm").
    string? EventStart = null,
    // Nur bei event_confirmation: Ende, falls in der Nachricht genannt.
    string? EventEnd = null,
    // Nur bei event_confirmation: Ort/Adresse.
    string? EventLocation = null,
    // Ort, Anlass, weitere Personen: damit werden Kalender, Chats und Mails durchsucht.
    IReadOnlyList<string>? SearchTerms = null,
    // false: Die Nachricht hängt an etwas, dessen Zeit feststeht oder die der Andere nennen muss — keine Zeiten raten.
    bool NeedsSlots = true,
    // morning, noon, afternoon, evening oder "HH:mm".
    string? TimeOfDay = null,
    // Kürzel des Termins aus dem Zusammenhang, um den es geht ("K1").
    string? RelatedEvent = null,
    // Was der User zum Zusammenhang wissen sollte.
    string? ContextNote = null);

/// <summary>Intent-Werte des Klassifizierers (zugleich <c>Suggestion.Intent</c>).</summary>
public static class Intents
{
    /// <summary>Jemand fragt nach einem Termin — Slots vorschlagen + Antwort-Entwurf.</summary>
    public const string ScheduleRequest = "schedule_request";
    /// <summary>Fester Termin steht schon (Reservierung, Buchung, Einladung) — ein Klick trägt ihn ein.</summary>
    public const string EventConfirmation = "event_confirmation";
}
