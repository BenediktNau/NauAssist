namespace NauAssist.Backend.Features.Infrastructure.Llm;

/// <summary>
/// Auswahl des HTTP-Clients für LLM-Aufrufe (Chat und Verbindungstest).
/// Der Betreiber-Host (globale Vorgabe, typischerweise ein Ollama im LAN) ist vertraut.
/// Jeder vom User eingetragene Host läuft über den SSRF-gehärteten Client
/// (<see cref="NauAssist.Backend.Features.Web.SsrfGuard"/>), damit ein User den Server nicht als Türöffner ins interne
/// Netz nutzen kann. Ohne Auth (Single-User) gibt es keine fremden User ⇒ kein Filter.
/// </summary>
public static class LlmHttp
{
    public const string TrustedClientName = "Ollama";
    public const string GuardedClientName = "LlmGuarded";

    public static string ClientNameFor(string host, string? operatorHost, bool authEnabled)
    {
        if (!authEnabled) return TrustedClientName;
        return operatorHost is not null && SameHost(host, operatorHost) ? TrustedClientName : GuardedClientName;
    }

    private static bool SameHost(string a, string b) =>
        string.Equals(a.Trim().TrimEnd('/'), b.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
}
