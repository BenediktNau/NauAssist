using System.Net;
using AwesomeAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Web;

namespace NauAssist.Backend.Tests.Features.Web;

public sealed class DuckDuckGoWebSearchTests
{
    // Aufbau wie die echte Trefferseite von html.duckduckgo.com: Anzeige, zwei Treffer, ein Duplikat.
    private const string ResultPage = """
        <html><body><div id="links" class="results">
          <div class="result results_links results_links_deep result--ad">
            <h2 class="result__title">
              <a rel="nofollow" class="result__a" href="//duckduckgo.com/y.js?ad_domain=shop.example&amp;ad_provider=x">Anzeige</a>
            </h2>
            <a class="result__snippet" href="//duckduckgo.com/y.js?ad_domain=shop.example">Werbetext</a>
          </div>
          <div class="result results_links results_links_deep web-result">
            <h2 class="result__title">
              <a rel="nofollow" class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.org%2Ffluege%3Fnach%3DNYC%26jahr%3D2027&amp;rut=abc">Flüge nach <b>New York</b> &amp; zurück</a>
            </h2>
            <a class="result__snippet" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.org%2Ffluege">Günstige <b>Flüge</b>
               ab Frankfurt.</a>
          </div>
          <div class="result results_links results_links_deep web-result">
            <h2 class="result__title">
              <a rel="nofollow" class="result__a" href="https://direkt.example.com/seite">Direkter Link</a>
            </h2>
          </div>
          <div class="result results_links results_links_deep web-result">
            <h2 class="result__title">
              <a rel="nofollow" class="result__a" href="https://direkt.example.com/seite">Duplikat</a>
            </h2>
            <a class="result__snippet" href="https://direkt.example.com/seite">Gehört zum Duplikat</a>
          </div>
        </div></body></html>
        """;

    private sealed class StubHandler : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string Body { get; set; } = ResultPage;
        public List<Uri> Requests { get; } = [];
        public string? UserAgent { get; private set; }
        public string? AcceptLanguage { get; private set; }
        public Version? Version { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            // Sofort festhalten: die Anfrage wird nach dem Senden entsorgt.
            UserAgent = string.Join(' ', request.Headers.GetValues("User-Agent"));
            AcceptLanguage = string.Join(',', request.Headers.GetValues("Accept-Language"));
            Version = request.Version;
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Body) });
        }
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static DuckDuckGoWebSearch Create(StubHandler handler, WebOptions? options = null)
        => new(
            new StubFactory(handler),
            new MemoryCache(new MemoryCacheOptions()),
            Options.Create(options ?? new WebOptions()),
            NullLogger<DuckDuckGoWebSearch>.Instance);

    [Fact]
    public void ParseResults_ExtractsTargetUrlTitleAndSnippet_SkipsAdsAndDuplicates()
    {
        var hits = DuckDuckGoWebSearch.ParseResults(ResultPage);

        hits.Should().HaveCount(2);
        hits[0].Url.Should().Be("https://example.org/fluege?nach=NYC&jahr=2027");
        hits[0].Title.Should().Be("Flüge nach New York & zurück");
        hits[0].Snippet.Should().Be("Günstige Flüge ab Frankfurt.");
        hits[1].Url.Should().Be("https://direkt.example.com/seite");
        hits[1].Title.Should().Be("Direkter Link");
        // Das Snippet des Duplikats darf nicht dem Treffer davor zugeschlagen werden.
        hits[1].Snippet.Should().BeEmpty();
    }

    [Fact]
    public void ParseResults_TruncatesLongSnippets()
    {
        var page = $"""
            <a class="result__a" href="https://example.org/">T</a>
            <a class="result__snippet" href="https://example.org/">{new string('x', 1000)}</a>
            """;

        var hit = DuckDuckGoWebSearch.ParseResults(page).Single();

        hit.Snippet.Length.Should().Be(DuckDuckGoWebSearch.MaxSnippetChars + 1);
        hit.Snippet.Should().EndWith("…");
    }

    [Theory]
    [InlineData("//duckduckgo.com/y.js?ad_domain=x")]
    [InlineData("//duckduckgo.com/l/?uddg=javascript%3Aalert(1)")]
    [InlineData("/relativ")]
    [InlineData("")]
    public void ResolveTargetUrl_RejectsAdsAndNonHttp(string href)
        => DuckDuckGoWebSearch.ResolveTargetUrl(href).Should().BeNull();

    [Fact]
    public async Task Search_SendsQueryAndRegion_AndLimitsResults()
    {
        var handler = new StubHandler();
        var search = Create(handler, new WebOptions { SearchRegion = "us-en" });

        var hits = await search.SearchAsync("flug new york & zurück", 1, CancellationToken.None);

        hits.Should().HaveCount(1);
        var uri = handler.Requests.Single();
        uri.Host.Should().Be("html.duckduckgo.com");
        uri.Query.Should().Contain("q=flug%20new%20york%20%26%20zur%C3%BCck").And.Contain("kl=us-en");
    }

    [Fact]
    public async Task Search_SendsBrowserLikeHeaders()
    {
        var handler = new StubHandler();
        var search = Create(handler);

        await search.SearchAsync("x", 5, CancellationToken.None);

        handler.UserAgent.Should().StartWith("Mozilla/5.0");
        handler.AcceptLanguage.Should().StartWith("de-DE,de");
        handler.Version.Should().Be(HttpVersion.Version20);
    }

    [Theory]
    [InlineData("de-de", "de-DE,de;q=0.9,en;q=0.7")]
    [InlineData("us-en", "en-US,en;q=0.9")]
    [InlineData("", "en-US,en;q=0.9")]
    public void AcceptLanguage_FollowsSearchRegion(string region, string expected)
        => DuckDuckGoWebSearch.AcceptLanguage(region).Should().Be(expected);

    [Fact]
    public async Task Search_RepeatedQuery_IsServedFromCache()
    {
        var handler = new StubHandler();
        var search = Create(handler);

        await search.SearchAsync("RTX 6000", 1, CancellationToken.None);
        var second = await search.SearchAsync("  rtx 6000 ", 5, CancellationToken.None);

        handler.Requests.Should().HaveCount(1);
        second.Should().HaveCount(2); // Cache hält die volle Seite, nicht nur maxResults des ersten Aufrufs
    }

    [Theory]
    [InlineData(HttpStatusCode.Accepted)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task Search_WhenThrottled_ReturnsEmptyAndPausesFurtherRequests(HttpStatusCode status)
    {
        var handler = new StubHandler { Status = status };
        var search = Create(handler);

        (await search.SearchAsync("a", 5, CancellationToken.None)).Should().BeEmpty();
        handler.Status = HttpStatusCode.OK;
        (await search.SearchAsync("b", 5, CancellationToken.None)).Should().BeEmpty();

        handler.Requests.Should().HaveCount(1);
    }

    [Fact]
    public async Task Search_ServerError_ReturnsEmptyWithoutThrowing()
    {
        var search = Create(new StubHandler { Status = HttpStatusCode.InternalServerError });

        (await search.SearchAsync("x", 5, CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public void HtmlToText_DropsNavigationFooterAndComments()
    {
        var text = HttpWebFetch.HtmlToText("""
            <nav><a href="/">Start</a></nav><!-- versteckt -->
            <main><h1>Titel</h1><p>Inhalt &amp; mehr</p></main>
            <aside>Werbung</aside><footer>Impressum</footer>
            """);

        text.Should().Be("Titel Inhalt & mehr");
    }
}
