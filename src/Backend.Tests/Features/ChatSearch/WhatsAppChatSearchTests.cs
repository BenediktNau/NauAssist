using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.WhatsApp;
using NauAssist.Backend.Features.ChatSearch;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.ChatSearch;

/// <summary>Läuft durch den echten Sidecar-Client, damit auch das JSON-Format geprüft ist.</summary>
public sealed class WhatsAppChatSearchTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly ChatSearchQuery Query = new(["arzt"], "Praxis", Now.AddDays(-1), null, 5);

    private const string Response = """
        {"messages":[{"seq":7,"sessionId":"sess1","msgId":"m7","chatId":"49111@s.whatsapp.net","chatName":"Praxis",
          "sender":"49111@s.whatsapp.net","senderName":"Anna","text":"18:30 beim Arzt","ts":1797933600000,"fromMe":false}],
         "truncated":true,"chats":["Praxis"],"oldestTs":1797933600000}
        """;

    private static async Task<(WhatsAppChatSearch Search, FakeHttp Http)> BuildAsync(
        TempSqliteDb db, string[] allowlist, bool owned = true, HttpStatusCode status = HttpStatusCode.OK)
    {
        var user = new UserContextHolder();
        var accounts = new SourceAccountRepository(db.AppDb, user);
        var sessions = new WhatsAppSessionRepository(db.AppDb, user);
        await accounts.AddAsync("whatsapp", "WA", """{"sessionId":"sess1"}""", allowlist, Now, Ct);
        if (owned) await sessions.ClaimAsync("sess1", Now, Ct);
        var http = new FakeHttp(status, Response);
        return (new WhatsAppChatSearch(accounts, sessions, new WhatsAppSidecarClient(http), Options.Create(new WhatsAppOptions()),
            NullLogger<WhatsAppChatSearch>.Instance), http);
    }

    [Fact]
    public async Task SendsAllowlistAndFilters_AndMapsHits()
    {
        using var db = new TempSqliteDb();
        var (search, http) = await BuildAsync(db, ["49111@s.whatsapp.net"]);

        var result = await search.SearchAsync(Query, Ct);

        http.Path.Should().Be("/sessions/sess1/search");
        var body = JsonDocument.Parse(http.Body!).RootElement;
        body.GetProperty("chatIds")[0].GetString().Should().Be("49111@s.whatsapp.net");
        body.GetProperty("terms")[0].GetString().Should().Be("arzt");
        body.GetProperty("chat").GetString().Should().Be("Praxis");
        body.GetProperty("from").GetInt64().Should().Be(Now.AddDays(-1).ToUnixTimeMilliseconds());
        body.GetProperty("limit").GetInt32().Should().Be(5);

        result.Truncated.Should().BeTrue();
        result.Chats.Should().Equal("Praxis");
        result.Hits.Should().ContainSingle().Which.Should().Be(new ChatSearchHit(
            "whatsapp", "Praxis", "Anna", false, "18:30 beim Arzt", DateTimeOffset.FromUnixTimeMilliseconds(1797933600000)));
    }

    [Fact]
    public async Task Photo_SendsTheReleaseForTheSidecarToCheck()
    {
        using var db = new TempSqliteDb();
        var (search, http) = await BuildAsync(db, ["49111@s.whatsapp.net"]);

        (await search.GetPhotoAsync("1-7", Ct)).Should().NotBeEmpty();

        http.Path.Should().Be("/sessions/sess1/photos/7");
        JsonDocument.Parse(http.Body!).RootElement.GetProperty("chatIds")[0].GetString().Should().Be("49111@s.whatsapp.net");
    }

    [Theory]
    [InlineData(true, "2-7")]
    [InlineData(true, "1-x")]
    [InlineData(false, "1-7")]
    public async Task Photo_FromForeignAccountOrSession_IsNotRequested(bool owned, string id)
    {
        using var db = new TempSqliteDb();
        var (search, http) = await BuildAsync(db, ["49111@s.whatsapp.net"], owned);

        await FluentActions.Awaiting(() => search.GetPhotoAsync(id, Ct)).Should().ThrowAsync<ArgumentException>();
        http.Path.Should().BeNull();
    }

    [Fact]
    public async Task WithoutReleasedChats_OrForeignSession_DoesNotAskTheSidecar()
    {
        using var db = new TempSqliteDb();
        var (search, http) = await BuildAsync(db, []);
        (await search.SearchAsync(Query, Ct)).Chats.Should().BeEmpty();
        http.Path.Should().BeNull();

        using var db2 = new TempSqliteDb();
        var (foreign, http2) = await BuildAsync(db2, ["49111@s.whatsapp.net"], owned: false);
        (await foreign.SearchAsync(Query, Ct)).Hits.Should().BeEmpty();
        http2.Path.Should().BeNull();
    }

    [Fact]
    public async Task AllDirectChats_AndExclusions_AreSentToTheSidecar()
    {
        using var db = new TempSqliteDb();
        var (search, http) = await BuildAsync(db, []);
        var accounts = new SourceAccountRepository(db.AppDb, new UserContextHolder());
        var id = (await accounts.ListAsync("whatsapp", Ct)).Single().Id;
        await accounts.UpdateAsync(id, null, null, null, null, Now, Ct, allDirectChats: true, blocklist: ["49111@s.whatsapp.net"]);

        await search.SearchAsync(Query, Ct);

        var body = JsonDocument.Parse(http.Body!).RootElement;
        body.GetProperty("allDirect").GetBoolean().Should().BeTrue();
        body.GetProperty("excludeIds")[0].GetString().Should().Be("49111@s.whatsapp.net");
    }

    [Fact]
    public async Task UnknownSession_IsAFailure_NotAnEmptyResult()
    {
        using var db = new TempSqliteDb();
        var (search, _) = await BuildAsync(db, ["49111@s.whatsapp.net"], status: HttpStatusCode.NotFound);

        await search.Invoking(s => s.SearchAsync(Query, Ct)).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task OneBrokenAccount_KeepsHitsOfTheOthers()
    {
        using var db = new TempSqliteDb();
        var (search, http) = await BuildAsync(db, ["49111@s.whatsapp.net"]);
        var user = new UserContextHolder();
        await new SourceAccountRepository(db.AppDb, user)
            .AddAsync("whatsapp", "Alt", """{"sessionId":"gone"}""", ["49222@s.whatsapp.net"], Now, Ct);
        await new WhatsAppSessionRepository(db.AppDb, user).ClaimAsync("gone", Now, Ct);
        http.MissingSession = "gone";

        var result = await search.SearchAsync(Query, Ct);

        result.Hits.Should().ContainSingle();
        result.Unavailable.Should().Equal("whatsapp (Alt)");
    }

    private sealed class FakeHttp(HttpStatusCode status, string response) : HttpMessageHandler, IHttpClientFactory
    {
        public string? Path { get; private set; }
        public string? Body { get; private set; }
        public string? MissingSession { get; set; }

        public HttpClient CreateClient(string name) =>
            new(this, disposeHandler: false) { BaseAddress = new Uri("http://sidecar/") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Path = request.RequestUri!.AbsolutePath;
            Body = await request.Content!.ReadAsStringAsync(ct);
            var code = MissingSession is not null && Path.Contains(MissingSession) ? HttpStatusCode.NotFound : status;
            return new HttpResponseMessage(code) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }
}
