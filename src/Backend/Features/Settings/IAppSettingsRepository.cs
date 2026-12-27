namespace NauAssist.Backend.Features.Settings;

public interface IAppSettingsRepository
{
    Task<LlmSettings> GetLlmAsync(CancellationToken ct);
    Task SetLlmAsync(LlmSettings settings, CancellationToken ct);

    Task<OllamaUserSettings> GetOllamaAsync(CancellationToken ct);
    /// <summary>
    /// Hat der aktuelle Nutzer ein eigenes, vollständiges Sprachmodell eingerichtet? Ohne Auth
    /// (Single-User) immer true. Es gibt keinen Rückgriff auf die Werte des Betreibers.
    /// </summary>
    Task<bool> IsLlmConfiguredAsync(CancellationToken ct);
    Task SetOllamaAsync(OllamaUserSettings settings, CancellationToken ct);
    /// <summary>Nur der vom aktuellen User selbst gespeicherte API-Key (nie der Betreiber-Key).</summary>
    Task<string?> GetOwnOllamaApiKeyAsync(CancellationToken ct);

    Task<CalendarUserSettings> GetCalendarAsync(CancellationToken ct);
    Task SetCalendarAsync(CalendarUserSettings settings, CancellationToken ct);

    /// <summary>Kalender-Anbieter des Nutzers (Standard: Google).</summary>
    Task<CalendarProviderKind> GetCalendarProviderAsync(CancellationToken ct);
    Task SetCalendarProviderAsync(CalendarProviderKind kind, CancellationToken ct);

    /// <summary>CalDAV-Zugang des Nutzers; null, wenn keine URL gespeichert ist.</summary>
    Task<CalDavSettings?> GetCalDavAsync(CancellationToken ct);

    /// <summary>Speichert den CalDAV-Zugang (Passwort verschlüsselt) und stellt den Anbieter auf CalDAV.</summary>
    Task SetCalDavAsync(CalDavSettings settings, CancellationToken ct);

    /// <summary>Null, wenn ClientId leer ist; sonst gefülltes Record.</summary>
    Task<GoogleCredentials?> GetGoogleCredentialsAsync(CancellationToken ct);

    /// <summary>Speichert Credentials und löscht in derselben Transaktion alle google_oauth-Einträge.</summary>
    Task SetGoogleCredentialsAsync(GoogleCredentials credentials, CancellationToken ct);

    /// <summary>Lese den Persona-Memory-Text (max 400 Zeichen). Leer wenn nichts gesetzt.</summary>
    Task<string> GetUserPersonaAsync(CancellationToken ct);

    /// <summary>Speichert den Persona-Memory-Text. Wird hart auf 400 Zeichen gekürzt.</summary>
    Task SetUserPersonaAsync(string text, CancellationToken ct);

    /// <summary>Eigene Obergrenze der Tool-Runden pro Nachricht; null = Vorgabe des Servers.</summary>
    Task<int?> GetMaxToolIterationsAsync(CancellationToken ct);

    /// <summary>null stellt die Vorgabe des Servers wieder her.</summary>
    Task SetMaxToolIterationsAsync(int? value, CancellationToken ct);

    /// <summary>Liefert VAPID-Keys + Subject. Public/Private können leer sein, wenn noch nichts generiert wurde.</summary>
    Task<VapidSettings> GetVapidAsync(CancellationToken ct);

    /// <summary>Speichert VAPID-Public/Private/Subject — atomar.</summary>
    Task SetVapidAsync(VapidSettings vapid, CancellationToken ct);

    /// <summary>Liefert Pushover-Token/User-Key. Können leer sein, wenn noch nichts gesetzt wurde.</summary>
    Task<PushoverSettings> GetPushoverAsync(CancellationToken ct);

    /// <summary>Speichert Pushover-Token/User-Key — atomar.</summary>
    Task SetPushoverAsync(PushoverSettings settings, CancellationToken ct);
}
