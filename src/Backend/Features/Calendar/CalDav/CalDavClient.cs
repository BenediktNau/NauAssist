using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;
using NauAssist.Backend.Features.Calendar.Google;
using NauAssist.Backend.Features.Settings;

namespace NauAssist.Backend.Features.Calendar.CalDav;

public sealed record CalDavResource(string Href, string? ETag, string CalendarData);

/// <summary>
/// Schlanker CalDAV-Zugriff auf eine Kalender-Collection (RFC 4791): REPORT, GET, PUT, DELETE.
/// Bewusst ohne externe Bibliothek; das iCalendar-Format übernimmt Ical.Net im Provider.
/// </summary>
public sealed class CalDavClient
{
    private const int MaxResponseBytes = 5 * 1024 * 1024;
    private static readonly XNamespace Dav = "DAV:";
    private static readonly XNamespace Cal = "urn:ietf:params:xml:ns:caldav";

    private readonly HttpClient _http;
    private readonly Uri _collection;
    private readonly AuthenticationHeaderValue _auth;

    public CalDavClient(HttpClient http, CalDavSettings settings)
    {
        _http = http;
        _collection = new Uri(settings.Url.EndsWith('/') ? settings.Url : settings.Url + "/");
        _auth = Basic(settings.Username, settings.Password);
    }

    public async Task<IReadOnlyList<CalDavResource>> QueryAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var body = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <c:calendar-query xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav">
              <d:prop><d:getetag/><c:calendar-data/></d:prop>
              <c:filter><c:comp-filter name="VCALENDAR"><c:comp-filter name="VEVENT">
                <c:time-range start="{Utc(from)}" end="{Utc(to)}"/>
              </c:comp-filter></c:comp-filter></c:filter>
            </c:calendar-query>
            """;
        using var req = Request(new HttpMethod("REPORT"), _collection, body);
        req.Headers.Add("Depth", "1");
        var xml = await SendForXmlAsync(_http, req, ct);

        return xml.Descendants(Dav + "response")
            .Select(r => new CalDavResource(
                Href: (string?)r.Element(Dav + "href") ?? "",
                ETag: (string?)r.Descendants(Dav + "getetag").FirstOrDefault(),
                CalendarData: (string?)r.Descendants(Cal + "calendar-data").FirstOrDefault() ?? ""))
            .Where(r => r.Href.Length > 0 && r.CalendarData.Length > 0 && IsOwn(r.Href))
            .ToList();
    }

    public async Task<CalDavResource?> GetAsync(string href, CancellationToken ct)
    {
        using var req = Request(HttpMethod.Get, Resolve(href), null);
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        EnsureSuccess(res);
        var data = await ReadLimitedAsync(res.Content, ct);
        return new CalDavResource(href, res.Headers.ETag?.ToString(), data);
    }

    /// <summary>Legt eine neue Ressource an (<c>If-None-Match: *</c>) und liefert ihren Href.</summary>
    public async Task<string> CreateAsync(string ics, CancellationToken ct)
    {
        var href = _collection.AbsolutePath + Guid.NewGuid().ToString("N") + ".ics";
        using var req = Request(HttpMethod.Put, Resolve(href), ics, "text/calendar");
        req.Headers.TryAddWithoutValidation("If-None-Match", "*");
        using var res = await _http.SendAsync(req, ct);
        EnsureSuccess(res);
        return href;
    }

    public async Task PutAsync(string href, string ics, string? etag, CancellationToken ct)
    {
        using var req = Request(HttpMethod.Put, Resolve(href), ics, "text/calendar");
        if (etag is not null) req.Headers.TryAddWithoutValidation("If-Match", etag);
        using var res = await _http.SendAsync(req, ct);
        EnsureSuccess(res);
    }

    public async Task DeleteAsync(string href, string? etag, CancellationToken ct)
    {
        using var req = Request(HttpMethod.Delete, Resolve(href), null);
        if (etag is not null) req.Headers.TryAddWithoutValidation("If-Match", etag);
        using var res = await _http.SendAsync(req, ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return;
        EnsureSuccess(res);
    }

    /// <summary>
    /// Sucht unter <paramref name="calendarHome"/> (z. B. SOGo <c>…/dav/{email}/Calendar/</c>) die erste
    /// Kalender-Collection mit Terminen; <c>personal</c> wird bevorzugt. Null, wenn keine gefunden.
    /// </summary>
    public static async Task<string?> DiscoverCalendarAsync(
        HttpClient http, Uri calendarHome, string username, string password, CancellationToken ct)
    {
        const string body = """
            <?xml version="1.0" encoding="utf-8"?>
            <d:propfind xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav">
              <d:prop><d:resourcetype/><c:supported-calendar-component-set/></d:prop>
            </d:propfind>
            """;
        using var req = new HttpRequestMessage(new HttpMethod("PROPFIND"), calendarHome)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/xml"),
        };
        req.Headers.Authorization = Basic(username, password);
        req.Headers.Add("Depth", "1");
        var xml = await SendForXmlAsync(http, req, ct);

        var calendars = xml.Descendants(Dav + "response")
            .Where(r => r.Descendants(Cal + "calendar").Any())
            .Where(r => r.Descendants(Cal + "comp").Any(c => (string?)c.Attribute("name") == "VEVENT"))
            .Select(r => (string?)r.Element(Dav + "href"))
            .Where(h => !string.IsNullOrEmpty(h))
            .Select(h => new Uri(calendarHome, h!).AbsoluteUri)
            .ToList();

        return calendars.FirstOrDefault(c => c.TrimEnd('/').EndsWith("/personal", StringComparison.OrdinalIgnoreCase))
            ?? calendars.FirstOrDefault();
    }

    /// <summary>
    /// Href → absolute URL, aber nur innerhalb der eigenen Collection. Sonst könnten eine manipulierte
    /// Event-ID oder eine Server-Antwort Zugangsdaten an fremde Hosts schicken (oder den SSRF-Schutz umgehen).
    /// </summary>
    public Uri Resolve(string href)
    {
        if (!Uri.TryCreate(_collection, href, out var uri)
            || uri.Scheme != _collection.Scheme
            || !string.Equals(uri.Authority, _collection.Authority, StringComparison.OrdinalIgnoreCase)
            || !Uri.UnescapeDataString(uri.AbsolutePath).StartsWith(
                Uri.UnescapeDataString(_collection.AbsolutePath), StringComparison.Ordinal)
            || uri.AbsolutePath.Contains("/../", StringComparison.Ordinal))
        {
            throw new ArgumentException("Termin-ID gehört nicht zu diesem Kalender.");
        }
        return uri;
    }

    private bool IsOwn(string href)
    {
        try { Resolve(href); return true; }
        catch (ArgumentException) { return false; }
    }

    private HttpRequestMessage Request(HttpMethod method, Uri uri, string? body, string mediaType = "application/xml")
    {
        var req = new HttpRequestMessage(method, uri);
        req.Headers.Authorization = _auth;
        if (body is not null) req.Content = new StringContent(body, Encoding.UTF8, mediaType);
        return req;
    }

    private static async Task<XDocument> SendForXmlAsync(HttpClient http, HttpRequestMessage req, CancellationToken ct)
    {
        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        EnsureSuccess(res);
        return XDocument.Parse(await ReadLimitedAsync(res.Content, ct));
    }

    private static void EnsureSuccess(HttpResponseMessage res)
    {
        if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new NotAuthenticatedException("CalDAV-Zugangsdaten falsch.");
        }
        if (res.StatusCode == HttpStatusCode.PreconditionFailed) throw new CalendarConflictException();
        if (res.StatusCode == HttpStatusCode.NotFound) throw new CalendarEventNotFoundException();
        res.EnsureSuccessStatusCode();
    }

    private static async Task<string> ReadLimitedAsync(HttpContent content, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes)
                throw new InvalidDataException($"CalDAV-Antwort größer als {MaxResponseBytes} Bytes.");
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static AuthenticationHeaderValue Basic(string user, string password) =>
        new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}")));

    private static string Utc(DateTimeOffset t) => t.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'");
}
