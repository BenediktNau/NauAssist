namespace NauAssist.Backend.Features.Mail;

/// <summary>
/// Bindet <c>AutonomousAgent:Mail</c>. <see cref="Enabled"/> ist Default false — der
/// Mail-Assistent ist opt-in (kein Postfach-Abgleich, keine Mail-Tools ohne Schalter).
/// </summary>
public sealed class MailOptions
{
    /// <summary>Feature-Schalter. Ohne diesen verhält sich alles wie bisher.</summary>
    public bool Enabled { get; set; }

    /// <summary>Wie viele Tage rückwirkend Posteingang und Gesendet gespiegelt werden.</summary>
    public int LookbackDays { get; set; } = 14;

    /// <summary>Ab wann eine wichtige, unbeantwortete Mail einen Hinweis auslöst.</summary>
    public int NudgeAfterHours { get; set; } = 24;

    /// <summary>Hinweise nur innerhalb dieses lokalen Zeitfensters (Stunde, inklusiv).</summary>
    public int NudgeWindowStartHour { get; set; } = 8;

    /// <summary>Ende des Hinweis-Zeitfensters (Stunde, exklusiv).</summary>
    public int NudgeWindowEndHour { get; set; } = 20;

    /// <summary>Kanäle für Hinweise (Wire-Namen der <c>INotificationChannel</c>).</summary>
    public string[] NudgeChannels { get; set; } = ["webpush", "pushover"];

    /// <summary>Obergrenze LLM-Einstufungen pro Tick (Kosten-/Last-Schutz).</summary>
    public int MaxTriagePerTick { get; set; } = 25;
}
