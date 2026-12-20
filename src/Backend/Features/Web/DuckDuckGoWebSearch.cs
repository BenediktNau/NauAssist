using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace NauAssist.Backend.Features.Web;

/// <summary>
/// <see cref="IWebSearch"/> direkt über den skriptfreien HTML-Endpunkt von DuckDuckGo
/// (<c>https://html.duckduckgo.com/html/?q=…</c>) — ein einzelner HTTP-GET, kein API-Key,
/// kein Zusatzdienst. Die Trefferseite wird per Regex auf Titel/URL/Snippet reduziert.
///
/// Der Endpunkt ist inoffiziell: DuckDuckGo drosselt zu viele Anfragen (HTTP 202/403/429
/// bzw. eine Seite ohne Treffer). Deshalb werden Ergebnisse gecacht und nach einer
/// Drosselung pausiert die Suche kurz, statt weiter anzufragen. Defensiv wie alle
/// <see cref="IWebSearch"/>-Implementierungen: jeder Fehler ⇒ leere Liste + Log.
/// </summary>
public sealed partial class DuckDuckGoWebSearch : IWebSearch
{
    public const string HttpClientName = "WebSearch";

    internal const int MaxSnippetChars = 300;

    private const string Endpoint = "https://html.duckduckgo.com/html/";
    private const string CooldownKey = "websearch:cooldown";

    private readonly IHttpClientFactory _httpFactory;
    private readonly IMemoryCache _cache;
    private readonly WebOptions _options;
    private readonly ILogger<DuckDuckGoWebSearch> _logger;

    public DuckDuckGoWebSearch(
        IHttpClientFactory httpFactory,
        IMemoryCache cache,
        IOptions<WebOptions> options,
        ILogger<DuckDuckGoWebSearch> logger)
    {
        _httpFactory = httpFactory;
        _cache = cache;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<IReadOnlyList<WebSearchHit>> SearchAsync(string query, int maxResults, CancellationToken ct)
    {
        query = query.Trim();
        if (query.Length == 0 || maxResults <= 0) return [];

        // Der Cache hält immer die volle Trefferseite; maxResults schneidet erst beim Ausliefern.
        var cacheKey = $"websearch:{_options.SearchRegion}:{query.ToLowerInvariant()}";
        if (_cache.TryGetValue(cacheKey, out IReadOnlyList<WebSearchHit>? cached) && cached is not null)
        {
            return Take(cached, maxResults);
        }

        if (_cache.TryGetValue(CooldownKey, out _))
        {
            _logger.LogWarning("Web-Suche '{Query}' übersprungen: DuckDuckGo drosselt gerade, Pause läuft.", query);
            return [];
        }

        var url = $"{Endpoint}?q={Uri.EscapeDataString(query)}";
        if (!string.IsNullOrWhiteSpace(_options.SearchRegion))
        {
            url += $"&kl={Uri.EscapeDataString(_options.SearchRegion)}";
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(_options.FetchTimeoutSeconds));

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            // DuckDuckGo beantwortet Anfragen, die nicht wie ein Browser aussehen, mit einer
            // Bot-Prüfung (HTTP 202). Deshalb: Browser-Kennung, die üblichen Header und HTTP/2.
            request.Version = HttpVersion.Version20;
            request.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
            request.Headers.TryAddWithoutValidation("User-Agent", _options.SearchUserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
            request.Headers.TryAddWithoutValidation("Accept-Language", AcceptLanguage(_options.SearchRegion));
            request.Headers.TryAddWithoutValidation("Referer", "https://html.duckduckgo.com/");
            request.Headers.TryAddWithoutValidation("Upgrade-Insecure-Requests", "1");

            using var client = _httpFactory.CreateClient(HttpClientName);
            using var response = await client.SendAsync(request, timeout.Token);

            // 202 = Bot-Challenge-Seite statt Treffern; 403/429 = harte Drosselung.
            if (response.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                _logger.LogWarning("DuckDuckGo drosselt (HTTP {Status}) — Suche pausiert für {Seconds}s.",
                    (int)response.StatusCode, _options.SearchCooldownSeconds);
                StartCooldown();
                return [];
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Web-Suche '{Query}' lieferte HTTP {Status}.", query, (int)response.StatusCode);
                return [];
            }

            var html = await response.Content.ReadAsStringAsync(timeout.Token);
            var hits = ParseResults(html);
            if (hits.Count == 0)
            {
                // Die Bot-Challenge kommt meist als 202, zur Sicherheit auch am Seiteninhalt erkennen.
                if (html.Contains("anomaly-modal", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogWarning("DuckDuckGo verlangt eine Bot-Prüfung — Suche pausiert für {Seconds}s.",
                        _options.SearchCooldownSeconds);
                    StartCooldown();
                }
                else
                {
                    _logger.LogInformation("Web-Suche '{Query}' ohne Treffer.", query);
                }

                return hits;
            }

            _cache.Set(cacheKey, hits, TimeSpan.FromSeconds(Math.Max(1, _options.SearchCacheSeconds)));
            return Take(hits, maxResults);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Web-Suche '{Query}' fehlgeschlagen.", query);
            return [];
        }
    }

    /// <summary>Region <c>de-de</c> ⇒ <c>de-DE,de;q=0.9,en;q=0.7</c>; ohne Region Englisch.</summary>
    internal static string AcceptLanguage(string region)
    {
        var parts = region.Split('-', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2) return "en-US,en;q=0.9";

        // DuckDuckGo schreibt Land-Sprache (de-de, us-en, ch-de).
        var (country, lang) = (parts[0].ToUpperInvariant(), parts[1].ToLowerInvariant());
        return lang == "en" ? $"en-{country},en;q=0.9" : $"{lang}-{country},{lang};q=0.9,en;q=0.7";
    }

    private void StartCooldown()
        => _cache.Set(CooldownKey, true, TimeSpan.FromSeconds(Math.Max(1, _options.SearchCooldownSeconds)));

    private static IReadOnlyList<WebSearchHit> Take(IReadOnlyList<WebSearchHit> hits, int maxResults)
        => hits.Count <= maxResults ? hits : hits.Take(maxResults).ToList();

    /// <summary>
    /// Zieht aus der DuckDuckGo-HTML-Trefferseite Titel, Ziel-URL und Snippet. Anzeigen
    /// (Weiterleitung über <c>/y.js</c>) und doppelte URLs werden übersprungen.
    /// </summary>
    internal static IReadOnlyList<WebSearchHit> ParseResults(string html)
    {
        var hits = new List<WebSearchHit>();
        if (string.IsNullOrEmpty(html)) return hits;

        var titles = TitleLinkRegex().Matches(html);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < titles.Count; i++)
        {
            var match = titles[i];
            var target = ResolveTargetUrl(WebUtility.HtmlDecode(match.Groups["href"].Value));
            if (target is null || !seen.Add(target)) continue;

            // Das Snippet gehört zum Treffer, wenn es vor dem nächsten Titel-Link steht.
            var blockEnd = i + 1 < titles.Count ? titles[i + 1].Index : html.Length;
            var snippetMatch = SnippetRegex().Match(html, match.Index + match.Length);
            var snippet = snippetMatch.Success && snippetMatch.Index < blockEnd
                ? CleanText(snippetMatch.Groups["text"].Value)
                : "";
            if (snippet.Length > MaxSnippetChars)
            {
                snippet = snippet[..MaxSnippetChars].TrimEnd() + "…";
            }

            var title = CleanText(match.Groups["text"].Value);
            hits.Add(new WebSearchHit(title.Length == 0 ? target : title, target, snippet));
        }

        return hits;
    }

    /// <summary>
    /// DuckDuckGo verlinkt Treffer über <c>//duckduckgo.com/l/?uddg=&lt;Ziel&gt;</c>. Liefert
    /// die eigentliche Ziel-URL, oder <c>null</c> für Anzeigen und alles, was kein http(s) ist.
    /// </summary>
    internal static string? ResolveTargetUrl(string href)
    {
        if (string.IsNullOrWhiteSpace(href)) return null;
        if (href.StartsWith("//", StringComparison.Ordinal)) href = "https:" + href;
        if (!Uri.TryCreate(href, UriKind.Absolute, out var uri)) return null;

        if (uri.Host.EndsWith("duckduckgo.com", StringComparison.OrdinalIgnoreCase))
        {
            if (!uri.AbsolutePath.StartsWith("/l/", StringComparison.Ordinal)) return null; // Anzeige (/y.js) o. Ä.

            var uddg = uri.Query.TrimStart('?').Split('&')
                .Select(p => p.Split('=', 2))
                .Where(p => p.Length == 2 && p[0] == "uddg")
                .Select(p => Uri.UnescapeDataString(p[1]))
                .FirstOrDefault();
            if (uddg is null || !Uri.TryCreate(uddg, UriKind.Absolute, out uri)) return null;
        }

        return uri.Scheme is "http" or "https" ? uri.ToString() : null;
    }

    private static string CleanText(string htmlFragment)
    {
        var withoutTags = TagRegex().Replace(htmlFragment, "");
        return WhitespaceRegex().Replace(WebUtility.HtmlDecode(withoutTags), " ").Trim();
    }

    [GeneratedRegex("""<a\b(?=[^>]*\bclass="[^"]*\bresult__a\b)[^>]*\bhref="(?<href>[^"]*)"[^>]*>(?<text>.*?)</a>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TitleLinkRegex();

    [GeneratedRegex("""<(?<tag>a|div|td)\b(?=[^>]*\bclass="[^"]*\bresult__snippet\b)[^>]*>(?<text>.*?)</\k<tag>>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SnippetRegex();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
