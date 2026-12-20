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
    string? EventLocation = null);

/// <summary>Intent-Werte des Klassifizierers (zugleich <c>Suggestion.Intent</c>).</summary>
public static class Intents
{
    /// <summary>Jemand fragt nach einem Termin — Slots vorschlagen + Antwort-Entwurf.</summary>
    public const string ScheduleRequest = "schedule_request";
    /// <summary>Fester Termin steht schon (Reservierung, Buchung, Einladung) — ein Klick trägt ihn ein.</summary>
    public const string EventConfirmation = "event_confirmation";
}
