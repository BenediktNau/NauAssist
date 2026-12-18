namespace NauAssist.Backend.Features.Infrastructure.Auth;

/// <summary>
/// Optionale Keycloak-Auth (BFF-Pattern). <see cref="Enabled"/> = false →
/// heutiges Single-User-Verhalten, kein Login, kein Keycloak nötig.
/// </summary>
public sealed class AuthOptions
{
    public bool Enabled { get; set; }

    /// <summary>Öffentliche Keycloak-Basis-URL ohne /realms/-Suffix (z.B. https://auth.example.com).</summary>
    public string Authority { get; set; } = "";

    public string Realm { get; set; } = "nauassist";

    public string ClientId { get; set; } = "nauassist-web";

    /// <summary>Confidential-Client-Secret — bleibt ausschließlich im Backend.</summary>
    public string ClientSecret { get; set; } = "";

    /// <summary>
    /// Optional: interne Keycloak-URL (z.B. http://keycloak:8080) für den
    /// OIDC-Backchannel übers Compose-Netz — vermeidet TLS-Hairpin durch den Proxy.
    /// </summary>
    public string? InternalUrl { get; set; }

    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>
    /// Keycloak-Realm-Rolle, die instanzweite Einstellungen ändern darf (LLM-Host/-Key,
    /// System-Prompt, Google-OAuth-Client). Alle anderen User dürfen nur ihre eigenen Daten ändern.
    /// </summary>
    public string AdminRole { get; set; } = "nauassist-admin";

    /// <summary>
    /// Session-/OIDC-Cookies nur über HTTPS senden. Default true; nur für lokale
    /// HTTP-Entwicklung (ohne TLS-Proxy) auf false stellen.
    /// </summary>
    public bool SecureCookies { get; set; } = true;

    /// <summary>
    /// Bekannte Entwicklungs-Secrets, die außerhalb von Development nicht akzeptiert werden.
    /// </summary>
    private static readonly string[] KnownDevSecrets = ["nauassist-dev-secret", "changeme", "secret"];

    public void Validate(bool isDevelopment = false)
    {
        if (!Enabled) return;
        if (string.IsNullOrWhiteSpace(Authority))
            throw new InvalidOperationException("Auth__Authority fehlt (Keycloak-Basis-URL ohne /realms/...).");
        if (string.IsNullOrWhiteSpace(Realm))
            throw new InvalidOperationException("Auth__Realm fehlt.");
        if (string.IsNullOrWhiteSpace(ClientId))
            throw new InvalidOperationException("Auth__ClientId fehlt.");
        if (string.IsNullOrWhiteSpace(ClientSecret))
            throw new InvalidOperationException("Auth__ClientSecret fehlt (confidential Client, BFF).");
        if (!isDevelopment && KnownDevSecrets.Contains(ClientSecret, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "Auth__ClientSecret ist ein bekanntes Entwicklungs-Secret. Bitte ein eigenes, zufälliges Secret setzen " +
                "(z.B. `openssl rand -hex 32`) — in Keycloak und in der App identisch.");
        if (string.IsNullOrWhiteSpace(AdminRole))
            throw new InvalidOperationException("Auth__AdminRole darf nicht leer sein.");
    }

    public string IssuerUrl => $"{Authority.TrimEnd('/')}/realms/{Realm}";
}
