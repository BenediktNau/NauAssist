namespace NauAssist.Backend.Features.Web;

/// <summary>
/// Bindet die top-level <c>Web</c>-Sektion. Steuert den Web-Zugriff von Chat-Tools und
/// Watch-Jobs: Such-Region, Cache/Drosselung der Suche sowie Fetch-Limits.
/// </summary>
public sealed class WebOptions
{
    /// <summary>DuckDuckGo-Region/Sprache der Treffer (<c>kl</c>-Parameter), z.B. <c>de-de</c>, <c>us-en</c>. Leer = keine Vorgabe.</summary>
    public string SearchRegion { get; set; } = "de-de";

    /// <summary>
    /// Wie lange Treffer einer Suchanfrage wiederverwendet werden. Schützt vor Drosselung,
    /// wenn Watch-Jobs dieselbe Anfrage im Sekundentakt stellen.
    /// </summary>
    public int SearchCacheSeconds { get; set; } = 600;

    /// <summary>Pause nach einer Drosselung durch die Suchmaschine, bevor wieder angefragt wird.</summary>
    public int SearchCooldownSeconds { get; set; } = 120;

    /// <summary>Obergrenze der Antwortgröße pro Fetch (Schutz gegen riesige Seiten).</summary>
    public int MaxFetchBytes { get; set; } = 2_000_000;

    /// <summary>Timeout pro Such-/Fetch-Aufruf.</summary>
    public int FetchTimeoutSeconds { get; set; } = 15;

    /// <summary>
    /// Browser-Kennung nur für die Suchanfrage an DuckDuckGo — mit <see cref="UserAgent"/>
    /// lehnt DuckDuckGo die Anfrage als Bot ab. Seitenabrufe nutzen weiter <see cref="UserAgent"/>.
    /// </summary>
    public string SearchUserAgent { get; set; } =
        "Mozilla/5.0 (X11; Linux x86_64; rv:140.0) Gecko/20100101 Firefox/140.0";

    /// <summary>Identifizierbarer User-Agent (Fairness gegenüber Shops, robots-freundlich).</summary>
    public string UserAgent { get; set; } = "NauAssist/1.0 (+https://github.com/BenediktNau/NauAssist)";
}
