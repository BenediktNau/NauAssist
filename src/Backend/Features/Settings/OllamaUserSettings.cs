namespace NauAssist.Backend.Features.Settings;

public sealed record OllamaUserSettings(
    string Host,
    string? ApiKey,
    int NumCtx,
    double Temperature,
    // Host der globalen Vorgabe (Betreiber). Nur dieser Host darf ohne SSRF-Schutz angefragt werden.
    string? OperatorHost = null);
