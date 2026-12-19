namespace NauAssist.Backend.Features.Calendar;

/// <summary>Termin existiert (nicht mehr) beim Kalender-Anbieter → 404.</summary>
public sealed class CalendarEventNotFoundException(string message = "Termin nicht gefunden.") : Exception(message);

/// <summary>Termin wurde zwischenzeitlich anderswo geändert (ETag-Konflikt) → 409.</summary>
public sealed class CalendarConflictException(string message = "Der Termin wurde zwischenzeitlich geändert. Bitte neu laden.")
    : Exception(message);
