using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.Calendar;
using NauAssist.Backend.Features.Events;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Mail;
using NauAssist.Backend.Features.Mail.Client;
using NauAssist.Backend.Features.Mail.Newsletters;
using NauAssist.Backend.Features.Notifications;
using NauAssist.Backend.Features.WatchJobs.Notify;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Mail;

public sealed class NewsletterTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly UnsubscribeInfo OneClick = new(
        UnsubscribeMethods.OneClick, new Uri("https://news.example.com/u?t=1"), null, new Uri("https://news.example.com/u?t=1"));
    private static readonly UnsubscribeInfo ByMail = new(UnsubscribeMethods.Mail, Mail: new("leave@example.com", "weg 42", ""));
    private static readonly UnsubscribeInfo ByPage = new(UnsubscribeMethods.Web, Page: new Uri("https://shop.example.com/abmelden"));

    private readonly TestAppFactory _factory = new();
    private readonly FakeMailGateway _gateway = new();
    private readonly FakeMailSender _sender = new();
    private readonly FakeLlmClient _llm = new();
    private readonly Web _web = new();
    private readonly Push _push = new();
    private readonly WebApplicationFactory<Program> _app;
    private readonly HttpClient _client;
    private DateTimeOffset _now = DateTimeOffset.Parse("2026-12-28T09:00:00Z");

    public NewsletterTests()
    {
        _app = _factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("AutonomousAgent:Mail:Enabled", "true");
            b.ConfigureServices(svc =>
            {
                svc.AddSingleton<IMailGateway>(_gateway);
                svc.AddSingleton<IMailClientGateway>(_gateway);
                svc.AddSingleton<IMailSender>(_sender);
                svc.AddSingleton<ILlmClient>(_llm);
                svc.AddSingleton<ICalendarProvider>(new FakeCalendarProvider());
                svc.AddSingleton<INotificationChannel>(_push);
                svc.AddSingleton<Func<DateTimeOffset>>(_ => () => _now);
                svc.AddHttpClient(NewsletterService.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _web);
            });
        });
        _client = _app.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
        _factory.Dispose();
    }

    // --- Kopfzeilen ---

    private static UnsubscribeInfo Read(bool junk, params (string Field, string Value)[] headers)
    {
        var list = new HeaderList();
        foreach (var (field, value) in headers) list.Add(field, value);
        return UnsubscribeInfo.Read(list, junk);
    }

    [Fact]
    public void Headers_PreferOneClick_ThenMail_ThenPage()
    {
        const string both = "<mailto:leave@example.com?subject=Weg%20damit&bcc=x@example.com>,\r\n <https://news.example.com/u?a=1,2>";
        var oneClick = Read(false, ("List-Unsubscribe", both), ("List-Unsubscribe-Post", "List-Unsubscribe=One-Click"));
        oneClick.Method.Should().Be(UnsubscribeMethods.OneClick);
        oneClick.OneClick!.AbsoluteUri.Should().Be("https://news.example.com/u?a=1,2");

        var mail = Read(false, ("List-Unsubscribe", both));
        mail.Method.Should().Be(UnsubscribeMethods.Mail);
        mail.OneClick.Should().BeNull();
        mail.Mail.Should().Be(new UnsubscribeMail("leave@example.com", "Weg damit", ""));

        Read(false, ("List-Unsubscribe", "https://news.example.com/u")).Method.Should().Be(UnsubscribeMethods.Web);
        // Ein Klick nur über eine gesicherte Verbindung.
        Read(false, ("List-Unsubscribe", "<http://news.example.com/u>"), ("List-Unsubscribe-Post", "List-Unsubscribe=One-Click"))
            .Method.Should().Be(UnsubscribeMethods.Web);
    }

    [Theory]
    [InlineData("<javascript:alert(1)>")]
    [InlineData("<file:///etc/passwd>")]
    [InlineData("<https://user:pw@example.com/>")]
    [InlineData("<mailto:a@example.com,b@example.com>")]
    [InlineData("NO")]
    public void Headers_IgnoreUnsafeTargets(string value) =>
        Read(false, ("List-Unsubscribe", value)).Method.Should().Be(UnsubscribeMethods.None);

    [Fact]
    public void Headers_FlagSpamAndForgedSenders()
    {
        (string, string) link = ("List-Unsubscribe", "<https://news.example.com/u>");
        Read(false, link).Suspicious.Should().BeFalse();
        Read(true, link).Suspicious.Should().BeTrue();
        Read(false, link, ("X-Spam-Flag", "YES")).Suspicious.Should().BeTrue();
        Read(false, link, ("Authentication-Results", "mx.example.org; dkim=pass; dmarc=fail header.from=bank.example")).Suspicious.Should().BeTrue();
        Read(false, link, ("Authentication-Results", "mx.example.org; dmarc (policy) = fail header.from=bank.example")).Suspicious.Should().BeTrue();
        Read(false, link, ("Authentication-Results", "mx.example.org; dmarc=pass")).Suspicious.Should().BeFalse();
    }

    // --- Abbestellen ---

    private async Task<long> AccountAsync()
    {
        using var scope = _app.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<SourceAccountRepository>().AddAsync(
            "imap", "privat",
            """{"imapHost":"imap.example.org","smtpHost":"smtp.example.org","username":"me@example.org","password":"x"}""",
            [], _now.AddDays(-30), Ct)).Id;
    }

    private void Add(uint uid, string from, UnsubscribeInfo? info, string folder = "INBOX", DateTimeOffset? at = null, bool seen = false, string to = "me@example.org")
    {
        var mail = _gateway.Add(folder, uid, $"Angebot {uid}", at ?? _now.AddDays(-1), from: from, automated: true);
        _gateway.Folders[folder][^1] = mail with { FromName = from.Split('@')[0], Seen = seen, ToAddresses = to, Newsletter = info is not null };
        if (info is not null) _gateway.Unsubscribe[uid] = info;
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(string url, object body)
    {
        using var res = await _client.PostAsJsonAsync(url, body);
        return (res.StatusCode, await res.Content.ReadFromJsonAsync<JsonElement>());
    }

    private Task<(HttpStatusCode Status, JsonElement Body)> UnsubscribeAsync(long account, uint uid, bool despiteWarning = false, uint validity = 1) =>
        PostAsync("/api/mail/unsubscribe", new { accountId = account, folder = "INBOX", uid, uidValidity = validity, despiteWarning });

    [Fact]
    public async Task OneClick_PostsAsSpecified_AndIsRemembered()
    {
        var account = await AccountAsync();
        Add(1, "news@example.com", OneClick);

        var (status, body) = await UnsubscribeAsync(account, 1);

        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("status").GetString().Should().Be("done");
        _web.Requests.Should().Equal("POST https://news.example.com/u?t=1 List-Unsubscribe=One-Click");
        _sender.Sent.Should().BeEmpty();
        var known = await _client.GetFromJsonAsync<JsonElement>("/api/mail/unsubscribed");
        known[0].GetProperty("address").GetString().Should().Be("news@example.com");
        known[0].GetProperty("ignoredFrom").GetDateTimeOffset().Should().Be(_now.AddDays(3));
    }

    [Fact]
    public async Task OneClick_Failing_OffersThePage_AndIsNotRemembered()
    {
        var account = await AccountAsync();
        Add(1, "news@example.com", OneClick);
        _web.Status = HttpStatusCode.Found;

        var (_, body) = await UnsubscribeAsync(account, 1);

        body.GetProperty("status").GetString().Should().Be("failed");
        body.GetProperty("url").GetString().Should().Be("https://news.example.com/u?t=1");
        (await _client.GetFromJsonAsync<JsonElement>("/api/mail/unsubscribed")).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task ByMail_IsSentFromTheAddressThatReceivedTheNewsletter()
    {
        var account = await AccountAsync();
        Add(1, "news@example.com", ByMail, to: "me+shop@example.org");

        (await UnsubscribeAsync(account, 1)).Body.GetProperty("status").GetString().Should().Be("mailed");

        var sent = _sender.Sent.Should().ContainSingle().Which.Message;
        sent.To.ToString().Should().Contain("leave@example.com");
        sent.Subject.Should().Be("weg 42");
        sent.From.Mailboxes.Single().Address.Should().Be("me+shop@example.org");
        sent.Sender!.Address.Should().Be("me@example.org");
        _gateway.SentCopies.Should().ContainSingle();
    }

    [Fact]
    public async Task ByPage_LeavesTheLastClickToTheUser()
    {
        var account = await AccountAsync();
        Add(1, "shop@example.com", ByPage);
        var (_, body) = await UnsubscribeAsync(account, 1);
        body.GetProperty("status").GetString().Should().Be("page");
        body.GetProperty("url").GetString().Should().Be("https://shop.example.com/abmelden");
        _web.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Refuses_Suspicious_Missing_AndForeign()
    {
        var account = await AccountAsync();
        Add(1, "bank@example.com", OneClick with { Suspicious = true });
        Add(2, "ohne@example.com", null);

        (await UnsubscribeAsync(account, 1)).Status.Should().Be(HttpStatusCode.BadRequest);
        (await UnsubscribeAsync(account, 2)).Status.Should().Be(HttpStatusCode.BadRequest);
        (await UnsubscribeAsync(account, 9)).Status.Should().Be(HttpStatusCode.BadRequest);
        (await UnsubscribeAsync(account, 1, despiteWarning: true, validity: 7)).Status.Should().Be(HttpStatusCode.BadRequest);
        _web.Requests.Should().BeEmpty();

        (await UnsubscribeAsync(account, 1, despiteWarning: true)).Status.Should().Be(HttpStatusCode.OK);
        using var foreign = await _client.PostAsJsonAsync("/api/mail/unsubscribe", new { accountId = account + 99, folder = "INBOX", uid = 1, uidValidity = 1 });
        foreign.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task OldMails_OnlyNewslettersOfExactlyThisSender_GoToTrash()
    {
        var account = await AccountAsync();
        _gateway.Folders["Shops"] = [];
        Add(1, "news@example.com", OneClick);
        Add(2, "news@example.com", OneClick, folder: "Shops", at: _now.AddYears(-2));
        Add(3, "news@example.com", null); // Bestellbestätigung
        Add(4, "die-news@example.com", OneClick);
        var target = new { accountId = account, addresses = new[] { "news@example.com" } };

        (await PostAsync("/api/mail/newsletters/old", target)).Body.GetProperty("count").GetInt32().Should().Be(2);
        var (_, moved) = await PostAsync("/api/mail/newsletters/trash", target);

        moved.GetProperty("complete").GetBoolean().Should().BeTrue();
        moved = moved.GetProperty("moved");
        moved.EnumerateArray().Select(m => m.GetProperty("folder").GetString()).Should().BeEquivalentTo("INBOX", "Shops");
        moved[0].GetProperty("to").GetArrayLength().Should().Be(1);
        _gateway.Folders["Trash"].Should().HaveCount(2);
        _gateway.Folders["INBOX"].Select(m => m.Uid).Should().Equal(3, 4);

        using var all = await _client.PostAsJsonAsync("/api/mail/newsletters/trash", new { accountId = account, addresses = Array.Empty<string>() });
        all.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task OldMails_FailingHalfway_StillReportsWhatWasMoved()
    {
        var account = await AccountAsync();
        _gateway.Folders["Shops"] = [];
        Add(1, "news@example.com", OneClick);
        Add(2, "news@example.com", OneClick, folder: "Shops");
        var target = new { accountId = account, addresses = new[] { "news@example.com" } };

        _gateway.FailMoveFrom = "Shops";
        var (status, body) = await PostAsync("/api/mail/newsletters/trash", target);

        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("complete").GetBoolean().Should().BeFalse();
        body.GetProperty("moved").EnumerateArray().Should().ContainSingle().Which.GetProperty("folder").GetString().Should().Be("INBOX");
    }

    // --- Chat ---

    private async Task<JsonElement> AskAsync(string args)
    {
        _llm.QueueResponse(new ToolCallChunk(new LlmToolCall("c1", "show_newsletters", JsonDocument.Parse(args).RootElement)));
        _llm.QueueResponse(new TextDeltaChunk("Hier ist die Auswahl."));
        using var res = await _client.PostAsJsonAsync("/api/chat", new { message = "Bestell ab" });
        var events = await SseTestConsumer.ConsumeAsync(await res.Content.ReadAsStreamAsync(), Ct);
        events.Select(e => e.Event).Should().Contain("done");
        var card = events.Where(e => e.Event == "newsletters").Select(e => e.Data).LastOrDefault();
        return card is null ? default : JsonSerializer.Deserialize<JsonElement>(card);
    }

    [Fact]
    public async Task Chat_ShowsACard_ButUnsubscribesNothing()
    {
        await AccountAsync();
        Add(1, "zalando@example.com", OneClick, seen: true);
        Add(2, "zalando@example.com", OneClick);
        Add(3, "betrug@example.com", OneClick with { Suspicious = true });
        Add(4, "shop@example.com", ByPage);

        var card = await AskAsync("{}");
        card.EnumerateArray().Select(s => s.GetProperty("address").GetString()).Should().Equal("zalando@example.com", "betrug@example.com", "shop@example.com");
        card[0].GetProperty("count").GetInt32().Should().Be(2);
        card[0].GetProperty("read").GetInt32().Should().Be(1);
        card.EnumerateArray().Should().OnlyContain(s => !s.GetProperty("selected").GetBoolean());

        var named = await AskAsync("""{"senders":["zalando","betrug","shop"]}""");
        named.EnumerateArray().Select(s => s.GetProperty("selected").GetBoolean()).Should().Equal(true, false, false);

        (await AskAsync("""{"never_read":true}""")).EnumerateArray().Select(s => s.GetProperty("name").GetString()).Should().Equal("betrug", "shop");

        _web.Requests.Should().BeEmpty();
        // Die Karte steht auch nach dem Neuladen noch im Verlauf.
        var history = await _client.GetFromJsonAsync<JsonElement>("/api/chat/history");
        history.GetRawText().Should().Contain("newsletters").And.Contain("zalando@example.com");
    }

    [Fact]
    public async Task Chat_NamingASenderLater_StillPreselectsIt()
    {
        await AccountAsync();
        Add(1, "zalando@example.com", OneClick);
        _llm.QueueResponse(new ToolCallChunk(new LlmToolCall("c0", "show_newsletters", JsonDocument.Parse("{}").RootElement)));

        var card = await AskAsync("""{"senders":["zalando"]}""");

        card.EnumerateArray().Should().ContainSingle().Which.GetProperty("selected").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Chat_WithoutHits_ShowsNoCard_AndHidesWhatIsUnsubscribed()
    {
        var account = await AccountAsync();
        Add(1, "news@example.com", OneClick);
        (await AskAsync("""{"senders":["Otto"]}""")).ValueKind.Should().Be(JsonValueKind.Undefined);
        await UnsubscribeAsync(account, 1);
        (await AskAsync("{}")).ValueKind.Should().Be(JsonValueKind.Undefined);

        Add(2, "news@example.com", OneClick, at: _now.AddDays(5));
        (await AskAsync("{}")).GetArrayLength().Should().Be(1);
    }

    // --- Kommt trotzdem ---

    [Fact]
    public async Task StillArriving_IsReportedOnce_AfterTheGracePeriod()
    {
        using var openApp = _app.Services.GetRequiredService<ProactiveEventBroker>().Subscribe(DefaultUser.Id);
        var account = await AccountAsync();
        Add(1, "news@example.com", OneClick);
        await UnsubscribeAsync(account, 1);
        await TickAsync();

        _now = _now.AddDays(1);
        Add(2, "news@example.com", OneClick, at: _now);
        await TickAsync();
        _push.Sent.Should().BeEmpty();

        _now = _now.AddDays(4);
        Add(3, "news@example.com", null, at: _now); // Bestellbestätigung zählt nicht.
        await TickAsync();
        _push.Sent.Should().BeEmpty();

        Add(4, "news@example.com", OneClick, at: _now);
        await TickAsync();
        Add(5, "news@example.com", OneClick, at: _now);
        await TickAsync();
        var sent = _push.Sent.Should().ContainSingle().Which;
        sent.Title.Should().Be("news schreibt trotz Abbestellung");
        sent.Url.Should().Be($"/?mail={account}%7CINBOX%7C4");
    }

    private Task TickAsync() => _app.Services.GetRequiredService<NotificationScheduler>().RunTickAsync(Ct);

    private sealed class Web : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add($"{request.Method} {request.RequestUri} {await request.Content!.ReadAsStringAsync(ct)}");
            return new HttpResponseMessage(Status);
        }
    }

    private sealed class Push : INotificationChannel
    {
        public List<WatchNotification> Sent { get; } = [];
        public string Name => "webpush";

        public Task<bool> SendAsync(WatchNotification notification, CancellationToken ct)
        {
            Sent.Add(notification);
            return Task.FromResult(true);
        }
    }
}
