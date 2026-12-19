using System.Net;
using System.Text;

namespace NauAssist.Backend.Tests.Helpers;

/// <summary>
/// Minimaler CalDAV-Server im Speicher (SOGo-ähnliche Antworten) für Tests:
/// Ressourcen unter einer Collection, ETags, REPORT/GET/PUT/DELETE und PROPFIND-Discovery.
/// </summary>
public sealed class FakeCalDavServer : HttpMessageHandler
{
    public const string Base = "https://mail.example";
    public const string Collection = "/SOGo/dav/a@example.org/Calendar/personal/";

    private readonly Dictionary<string, (string ETag, string Ics)> _resources = new();
    private int _etagCounter;

    public sealed record Recorded(HttpMethod Method, string Path, Dictionary<string, string> Headers, string? Body);
    public List<Recorded> Requests { get; } = [];

    /// <summary>Antwortet auf alles mit diesem Status (z. B. 401).</summary>
    public HttpStatusCode? ForceStatus { get; set; }

    /// <summary>Antwortet nur auf PUT mit diesem Status (z. B. 412 bei ETag-Konflikt).</summary>
    public HttpStatusCode? ForcePutStatus { get; set; }

    /// <summary>Hosts aller Anfragen (für SSRF-/Credential-Leak-Tests).</summary>
    public List<string> Hosts { get; } = [];

    /// <summary>Collections, die PROPFIND auf <c>…/Calendar/</c> liefert: (Pfad, unterstützt VEVENT).</summary>
    public List<(string Path, bool Events)> Calendars { get; } = [(Collection, true)];

    public string Put(string name, string ics)
    {
        var href = Collection + name;
        _resources[href] = (NextETag(), ics);
        return href;
    }

    public string? Ics(string href) => _resources.TryGetValue(href, out var r) ? r.Ics : null;
    public bool Exists(string href) => _resources.ContainsKey(href);

    private string NextETag() => $"\"e{++_etagCounter}\"";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
        Requests.Add(new Recorded(request.Method, path, headers, body));
        Hosts.Add(request.RequestUri.Host);

        if (ForceStatus is { } forced) return new HttpResponseMessage(forced);

        switch (request.Method.Method)
        {
            case "PROPFIND":
                return Multistatus(string.Concat(Calendars.Select(c => $"""
                    <d:response><d:href>{c.Path}</d:href><d:propstat><d:prop>
                      <d:resourcetype><d:collection/><c:calendar/></d:resourcetype>
                      <c:supported-calendar-component-set><c:comp name="{(c.Events ? "VEVENT" : "VTODO")}"/></c:supported-calendar-component-set>
                    </d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>
                    """)));
            case "REPORT":
                return Multistatus(string.Concat(_resources.Select(r => $"""
                    <d:response><d:href>{r.Key}</d:href><d:propstat><d:prop>
                      <d:getetag>{r.Value.ETag}</d:getetag>
                      <c:calendar-data>{System.Security.SecurityElement.Escape(r.Value.Ics)}</c:calendar-data>
                    </d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>
                    """)));
            case "GET":
                if (!_resources.TryGetValue(path, out var res)) return new HttpResponseMessage(HttpStatusCode.NotFound);
                var get = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(res.Ics, Encoding.UTF8, "text/calendar") };
                get.Headers.ETag = System.Net.Http.Headers.EntityTagHeaderValue.Parse(res.ETag);
                return get;
            case "PUT" when ForcePutStatus is { } putStatus:
                return new HttpResponseMessage(putStatus);
            case "PUT":
                var exists = _resources.TryGetValue(path, out var cur);
                if (headers.TryGetValue("If-None-Match", out var inm) && inm == "*" && exists)
                    return new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
                if (headers.TryGetValue("If-Match", out var im) && (!exists || im != cur.ETag))
                    return new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
                _resources[path] = (NextETag(), body ?? "");
                return new HttpResponseMessage(exists ? HttpStatusCode.NoContent : HttpStatusCode.Created);
            case "DELETE":
                return new HttpResponseMessage(_resources.Remove(path) ? HttpStatusCode.NoContent : HttpStatusCode.NotFound);
            default:
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
        }
    }

    private static HttpResponseMessage Multistatus(string responses) =>
        new((HttpStatusCode)207)
        {
            Content = new StringContent(
                $"""<?xml version="1.0" encoding="utf-8"?><d:multistatus xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav">{responses}</d:multistatus>""",
                Encoding.UTF8, "application/xml"),
        };
}
