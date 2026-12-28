using NauAssist.Backend.Features.Infrastructure.Persistence;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.Calendar;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Mail;
using NauAssist.Backend.Features.Mail.Client;
using NauAssist.Backend.Features.Mail.Rules;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Endpoints;

public sealed class MailEndpointsTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly TestAppFactory _factory = new();
    private readonly FakeMailGateway _gateway = new();
    private readonly FakeMailSender _sender = new();
    private readonly FakeLlmClient _llm = new();
    private readonly WebApplicationFactory<Program> _app;
    private readonly HttpClient _client;

    /// <summary>Uhr der App; erst nach dem Vorstellen werden Mails im Postausgang fällig.</summary>
    private DateTimeOffset _now = DateTimeOffset.UtcNow;

    public MailEndpointsTests()
    {
        _app = _factory.WithWebHostBuilder(b => b.ConfigureServices(svc =>
        {
            svc.AddSingleton<IMailGateway>(_gateway);
            svc.AddSingleton<IMailClientGateway>(_gateway);
            svc.AddSingleton<IMailSender>(_sender);
            svc.AddSingleton<ILlmClient>(_llm);
            svc.AddSingleton<ICalendarProvider>(new FakeCalendarProvider());
            svc.AddSingleton<Func<DateTimeOffset>>(_ => () => _now);
        }));
        _client = _app.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
        _factory.Dispose();
    }

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> work, string? user = null)
    {
        using var scope = _app.Services.CreateScope();
        if (user is not null) scope.ServiceProvider.GetRequiredService<IUserContextSetter>().Set(user);
        return await work(scope.ServiceProvider);
    }

    private async Task<long> AccountAsync(string name, string? user = null, string smtp = "smtp.example.org") => (await InScopeAsync(
        sp => sp.GetRequiredService<SourceAccountRepository>().AddAsync(
            "imap", name,
            JsonSerializer.Serialize(new { imapHost = "imap.example.org", smtpHost = smtp, username = $"{name}@example.org", password = "geheim" }),
            [], _now.AddDays(-30), Ct), user)).Id;

    private async Task<JsonElement> GetAsync(string url)
    {
        using var res = await _client.GetAsync(url);
        res.StatusCode.Should().Be(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpMethod method, string url, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
        using var res = await _client.SendAsync(request);
        var text = await res.Content.ReadAsStringAsync();
        return (res.StatusCode, text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text));
    }

    /// <summary>
    /// Verschickt alles Fällige. Der Hintergrunddienst der App läuft mit und kann sich eine Mail zuerst
    /// nehmen — dann warten, bis er sie verschickt hat.
    /// </summary>
    private async Task RunOutboxAsync()
    {
        await _app.Services.GetRequiredService<MailOutbox>().RunDueAsync(Ct);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            await using var db = _app.Services.GetRequiredService<AppDb>().CreateContext();
            if (!db.MailDrafts.Any(d => d.Status == MailDraftStatus.Sending)) return;
            await Task.Delay(20);
        }
    }

    private static object Draft(long account, string to = "anna@example.org", string html = "<div>Hallo</div>") =>
        new { accountId = account, to, cc = "", bcc = "", subject = "Betreff", bodyHtml = html, mode = "new" };

    [Fact]
    public async Task Accounts_HaveDistinctColors_AndNeverLeakPasswords()
    {
        var a = await AccountAsync("privat");
        await AccountAsync("arbeit");

        (await SendAsync(HttpMethod.Put, $"/api/mail/accounts/{a}", new { color = "#112233" })).Status.Should().Be(HttpStatusCode.NoContent);
        (await SendAsync(HttpMethod.Put, $"/api/mail/accounts/{a}", new { color = "red;x" })).Status.Should().Be(HttpStatusCode.BadRequest);

        var list = await GetAsync("/api/mail/accounts");
        list.GetRawText().Should().NotContain("geheim");
        list[0].GetProperty("color").GetString().Should().Be("#112233");
        list[0].GetProperty("address").GetString().Should().Be("privat@example.org");
        list[1].GetProperty("color").GetString().Should().NotBe("#112233");
    }

    [Fact]
    public async Task ForeignAccounts_AreInvisible()
    {
        var foreign = await AccountAsync("fremd", user: "someone-else");
        _gateway.Add(FakeMailGateway.InboxName, 1, "Geheim", _now);

        (await GetAsync("/api/mail/accounts")).GetArrayLength().Should().Be(0);
        foreach (var (method, url, body) in new (HttpMethod, string, object?)[]
                 {
                     (HttpMethod.Get, $"/api/mail/messages?accountId={foreign}", null),
                     (HttpMethod.Get, $"/api/mail/message?accountId={foreign}&folder=inbox&uid=1", null),
                     (HttpMethod.Get, $"/api/mail/attachment?accountId={foreign}&folder=inbox&uid=1&part=2", null),
                     (HttpMethod.Post, "/api/mail/move", new { accountId = foreign, folder = "inbox", uids = new[] { 1 }, target = "trash" }),
                     (HttpMethod.Post, "/api/mail/flags", new { accountId = foreign, folder = "inbox", uids = new[] { 1 }, seen = true }),
                     (HttpMethod.Post, "/api/mail/send", new { content = Draft(foreign) }),
                     (HttpMethod.Post, "/api/mail/ai/replies", new { accountId = foreign, folder = "inbox", uid = 1 }),
                 })
        {
            (await SendAsync(method, url, body)).Status.Should().Be(HttpStatusCode.NotFound, url);
        }
    }

    [Fact]
    public async Task CombinedInbox_MergesByDate_AndPagesWithoutGapsOrDuplicates()
    {
        var a = await AccountAsync("a");
        await AccountAsync("b");
        // Ungerade UIDs gehören Postfach a, gerade b; b ist dichter belegt als a.
        _gateway.Visible = (acc, m) => m.Uid % 3 == 0 == (acc.Id == a);
        for (uint uid = 1; uid <= 100; uid++) _gateway.Add(FakeMailGateway.InboxName, uid, $"M{uid}", _now.AddMinutes(-200 + uid));

        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var page = await GetAsync("/api/mail/messages" + (cursor is null ? "" : $"?cursor={Uri.EscapeDataString(cursor)}"));
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("subject").GetString()!));
            cursor = page.GetProperty("nextCursor").GetString();
        } while (cursor is not null);

        seen.Should().Equal(Enumerable.Range(1, 100).Reverse().Select(i => $"M{i}"));
    }

    [Fact]
    public async Task BrokenAccount_DoesNotHideTheOthers()
    {
        var bad = await AccountAsync("kaputt");
        await AccountAsync("gut");
        _gateway.BrokenAccounts.Add(bad);
        _gateway.Add(FakeMailGateway.InboxName, 1, "Da", _now);

        var page = await GetAsync("/api/mail/messages");

        page.GetProperty("items").GetArrayLength().Should().Be(1);
        page.GetProperty("errors")[0].GetProperty("accountId").GetInt64().Should().Be(bad);
        (await GetAsync("/api/mail/folders")).GetArrayLength().Should().Be(2);
        (await SendAsync(HttpMethod.Get, $"/api/mail/message?accountId={bad}&folder=inbox&uid=1")).Status.Should().Be(HttpStatusCode.BadGateway);
    }

    [Fact]
    public async Task PlusFolders_AreFoundOnce_AndKeptWhenEmptied()
    {
        var a = await AccountAsync("a");
        var bad = await AccountAsync("b");
        _gateway.BrokenAccounts.Add(bad);
        _gateway.Folders["Lego"] = [];
        _gateway.Folders["Privat"] = [];
        _gateway.Add("Lego", 901, "Bestellung", _now);
        _gateway.Add("Privat", 902, "Hallo", _now);
        _gateway.PlusFolders["Lego"] = "mail+lego@example.org";

        async Task<JsonElement> PlusAsync() => (await GetAsync("/api/mail/folders/plus")).EnumerateArray()
            .Single(x => x.GetProperty("accountId").GetInt64() == a).GetProperty("addresses");
        (await PlusAsync()).EnumerateObject().Should().ContainSingle().Which.Value.GetString().Should().Be("mail+lego@example.org");
        var probes = _gateway.PlusProbes.Count;
        _gateway.Folders["Lego"].Clear();
        (await PlusAsync()).EnumerateObject().Should().ContainSingle();

        _gateway.PlusProbes.Should().HaveCount(probes).And.Contain(["Lego", "Privat"]).And.NotContain(FakeMailGateway.InboxName);
        (await GetAsync("/api/mail/folders/plus")).EnumerateArray()
            .Single(x => x.GetProperty("accountId").GetInt64() == bad).GetProperty("addresses").ValueKind.Should().Be(JsonValueKind.Null);
    }

    private Task<MailRule> RuleIntoAsync(string folder, long? account) => InScopeAsync(sp => sp.GetRequiredService<MailRuleRepository>().CreateAsync(
        "Belege", account, null, new MailRuleConditions("shop@example.org", null, null, null),
        new MailRuleActions(folder, false, null, "steuer@example.org"), _now, Ct));

    [Fact]
    public async Task RenameFolder_TakesRulesAlong()
    {
        var a = await AccountAsync("a");
        _gateway.Folders["Alt"] = [];
        var rule = await RuleIntoAsync("Alt/2026", a);
        var other = await RuleIntoAsync("Altes", a);

        var res = await SendAsync(HttpMethod.Post, "/api/mail/folders/rename", new { accountId = a, path = "Alt", name = " Neu " });

        res.Status.Should().Be(HttpStatusCode.OK);
        res.Body.GetProperty("path").GetString().Should().Be("Neu");
        _gateway.Folders.Should().ContainKey("Neu").And.NotContainKey("Alt");
        var rules = await InScopeAsync(sp => sp.GetRequiredService<MailRuleRepository>().ListAsync(Ct));
        rules.Single(r => r.Id == rule.Id).Actions.Should().Be(rule.Actions with { MoveToFolder = "Neu/2026" });
        rules.Single(r => r.Id == other.Id).Actions.MoveToFolder.Should().Be("Altes");
    }

    [Fact]
    public async Task RenameFolder_RefusesWhenRuleCoversSeveralAccounts()
    {
        var a = await AccountAsync("a");
        await AccountAsync("b");
        _gateway.Folders["Alt"] = [];
        await RuleIntoAsync("Alt", null);

        var res = await SendAsync(HttpMethod.Post, "/api/mail/folders/rename", new { accountId = a, path = "Alt", name = "Neu" });

        res.Status.Should().Be(HttpStatusCode.BadRequest);
        _gateway.Folders.Should().ContainKey("Alt");
    }

    [Fact]
    public async Task DeleteFolder_RefusesWhileRuleSortsIntoIt()
    {
        var a = await AccountAsync("a");
        _gateway.Folders["Alt"] = [];
        var rule = await RuleIntoAsync("alt", null);

        var refused = await SendAsync(HttpMethod.Post, "/api/mail/folders/delete", new { accountId = a, path = "Alt" });
        refused.Status.Should().Be(HttpStatusCode.BadRequest);
        refused.Body.GetProperty("error").GetString().Should().Contain("Belege");

        await InScopeAsync(sp => sp.GetRequiredService<MailRuleRepository>().DeleteAsync(rule.Id, Ct));
        (await SendAsync(HttpMethod.Post, "/api/mail/folders/delete", new { accountId = a, path = "Alt" })).Status.Should().Be(HttpStatusCode.NoContent);
        _gateway.Folders.Should().NotContainKey("Alt");
    }

    [Fact]
    public async Task Attachments_AreAlwaysDownloads()
    {
        var a = await AccountAsync("a");
        using var res = await _client.GetAsync($"/api/mail/attachment?accountId={a}&folder=inbox&uid=1&part=2");

        res.Content.Headers.ContentType!.MediaType.Should().Be("application/octet-stream");
        res.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
    }

    [Theory]
    [InlineData("http://127.0.0.1/x.png")]
    [InlineData("http://169.254.169.254/latest")]
    public async Task ImageProxy_DoesNotReachInternalHosts(string url)
    {
        using var res = await _client.GetAsync("/api/mail/image?url=" + Uri.EscapeDataString(url));
        res.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.GetAsync("/api/mail/image?url=file:///etc/passwd")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Send_WaitsForUndoWindow_ThenSendsOnce_AndStoresCopy()
    {
        var a = await AccountAsync("a");
        _gateway.Add(FakeMailGateway.InboxName, 7, "Frage", _now);

        var (status, saved) = await SendAsync(HttpMethod.Post, "/api/mail/send", new
        {
            content = new
            {
                accountId = a, to = "Anna <anna@example.org>", cc = "", bcc = "chef@example.org", subject = "Re: Frage",
                bodyHtml = "<div>Ja <b>gern</b></div><script>x</script>", mode = "reply",
                refFolder = "INBOX", refUid = 7, refMessageId = "<msg-7@example.org>", refReferences = new[] { "alt@example.org" },
                attachments = new[] { new { fileName = "a.txt", contentType = "text/plain", base64 = "SGFsbG8=" } },
            },
        });
        status.Should().Be(HttpStatusCode.OK, saved.ToString());

        await RunOutboxAsync();
        _sender.Sent.Should().BeEmpty("das Rückgängig-Fenster läuft noch");

        _now = _now.AddSeconds(8);
        await RunOutboxAsync();
        await RunOutboxAsync();

        var mail = _sender.Sent.Should().ContainSingle().Subject.Message;
        mail.InReplyTo.Should().Be("msg-7@example.org");
        mail.References.Should().Equal("alt@example.org", "msg-7@example.org");
        mail.HtmlBody.Should().Contain("<b>gern</b>").And.NotContain("script");
        mail.TextBody.Should().Contain("Ja gern");
        mail.Bcc.Mailboxes.Single().Address.Should().Be("chef@example.org");
        mail.Attachments.Should().ContainSingle();
        _gateway.SentCopies.Should().ContainSingle();
        _gateway.AnsweredCalls.Should().Equal(("INBOX", 7u));
        (await GetAsync("/api/mail/drafts")).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Gmail_StoresSentItself_NoSecondCopy()
    {
        var a = await AccountAsync("a", smtp: "smtp.gmail.com");
        await SendAsync(HttpMethod.Post, "/api/mail/send", new { content = Draft(a) });
        _now = _now.AddSeconds(8);
        await RunOutboxAsync();

        _sender.Sent.Should().ContainSingle();
        _gateway.SentCopies.Should().BeEmpty();
    }

    [Fact]
    public async Task Undo_TurnsMailBackIntoDraft_AndLateUndoFails()
    {
        var a = await AccountAsync("a");
        var id = (await SendAsync(HttpMethod.Post, "/api/mail/send", new { content = Draft(a) })).Body.GetProperty("id").GetInt64();

        (await SendAsync(HttpMethod.Post, $"/api/mail/drafts/{id}/unschedule")).Status.Should().Be(HttpStatusCode.OK);
        _now = _now.AddMinutes(1);
        await RunOutboxAsync();
        _sender.Sent.Should().BeEmpty();

        await SendAsync(HttpMethod.Post, "/api/mail/send", new { id, content = Draft(a) });
        _now = _now.AddMinutes(1);
        await RunOutboxAsync();
        (await SendAsync(HttpMethod.Post, $"/api/mail/drafts/{id}/unschedule")).Status.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Undo_KeepsAttachments_ThroughAutosaveAndResend()
    {
        var a = await AccountAsync("a");
        object With(string file) => new
        {
            accountId = a, to = "anna@example.org", cc = "", bcc = "", subject = "Test", bodyHtml = "<div>Hallo</div>", mode = "new",
            attachments = new[] { new { fileName = file, contentType = "text/plain", base64 = "SGFsbG8=" } },
        };
        var id = (await SendAsync(HttpMethod.Post, "/api/mail/send", new { content = With("a.txt") })).Body.GetProperty("id").GetInt64();
        await SendAsync(HttpMethod.Post, $"/api/mail/drafts/{id}/unschedule");
        await SendAsync(HttpMethod.Post, "/api/mail/drafts", new { id, content = Draft(a) });
        await SendAsync(HttpMethod.Post, "/api/mail/send", new { id, content = With("b.txt"), keepAttachments = true });
        _now = _now.AddSeconds(8);
        await RunOutboxAsync();

        _sender.Sent.Should().ContainSingle().Which.Message.Attachments.Select(x => x.ContentDisposition?.FileName)
            .Should().BeEquivalentTo("a.txt", "b.txt");
    }

    [Fact]
    public async Task FailedSend_KeepsMailWithReason()
    {
        var a = await AccountAsync("a");
        _sender.Fail = new IOException("nicht erreichbar");
        await SendAsync(HttpMethod.Post, "/api/mail/send", new { content = Draft(a) });
        _now = _now.AddSeconds(8);
        await RunOutboxAsync();

        var draft = (await GetAsync("/api/mail/drafts"))[0];
        draft.GetProperty("status").GetString().Should().Be("failed");
        draft.GetProperty("error").GetString().Should().NotBeNullOrEmpty();
        draft.GetProperty("content").GetProperty("to").GetString().Should().Be("anna@example.org");
    }

    [Theory]
    [InlineData("")]
    [InlineData("quatsch")]
    public async Task Send_RejectsBadRecipients(string to)
    {
        var a = await AccountAsync("a");
        (await SendAsync(HttpMethod.Post, "/api/mail/send", new { content = Draft(a, to) })).Status.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Forwarding_RequiresExplicitConfirmation()
    {
        await AccountAsync("a");
        object Rule(string forward, string? confirm, string domain = "shop.example", string name = "R") =>
            new { name, fromDomain = domain, forwardTo = forward, confirmForwardTo = confirm, markSeen = false };

        var (refused, body) = await SendAsync(HttpMethod.Post, "/api/mail/rules", Rule("steuer@x.example", null));
        refused.Should().Be(HttpStatusCode.Conflict);
        body.GetProperty("code").GetString().Should().Be("forward_confirmation_required");
        (await GetAsync("/api/mail/rules")).GetProperty("rules").GetArrayLength().Should().Be(0);

        var (ok, created) = await SendAsync(HttpMethod.Post, "/api/mail/rules", Rule("steuer@x.example", "steuer@x.example"));
        ok.Should().Be(HttpStatusCode.OK);
        created.GetProperty("forwardPending").GetBoolean().Should().BeFalse();
        var url = $"/api/mail/rules/{created.GetProperty("id").GetInt64()}";

        (await SendAsync(HttpMethod.Put, url, Rule("steuer@x.example", null, name: "Umbenannt"))).Status.Should().Be(HttpStatusCode.OK);
        (await SendAsync(HttpMethod.Put, url, Rule("andere@x.example", null))).Status.Should().Be(HttpStatusCode.Conflict);
        (await SendAsync(HttpMethod.Put, url, Rule("steuer@x.example", null, domain: "example"))).Status.Should().Be(HttpStatusCode.Conflict);
        (await SendAsync(HttpMethod.Post, "/api/mail/rules", Rule("a@example.org", "a@example.org"))).Status
            .Should().Be(HttpStatusCode.BadRequest, "das ist das eigene Postfach");
    }

    [Fact]
    public async Task AgentRule_IsConfirmedOnlyForTheVersionTheUserSaw()
    {
        await AccountAsync("a");
        var rule = await InScopeAsync(sp => sp.GetRequiredService<MailRuleRepository>().CreateAsync(
            "Von Nau", null, null, new(null, "shop.example", null, null), new(null, false, null, "steuer@x.example"), _now, Ct));
        var url = $"/api/mail/rules/{rule.Id}/confirm-forward";
        var dto = (await GetAsync("/api/mail/rules")).GetProperty("rules")[0];
        dto.GetProperty("forwardPending").GetBoolean().Should().BeTrue();

        (await SendAsync(HttpMethod.Post, url, new { address = "steuer@x.example", version = _now.AddSeconds(-5) })).Status
            .Should().Be(HttpStatusCode.Conflict);
        var (status, confirmed) = await SendAsync(HttpMethod.Post, url,
            new { address = "steuer@x.example", version = dto.GetProperty("version").GetString() });
        status.Should().Be(HttpStatusCode.OK);
        confirmed.GetProperty("forwardPending").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task ReplySuggestions_AreParsed_CachedAndFenced()
    {
        var a = await AccountAsync("a");
        _gateway.Add(FakeMailGateway.InboxName, 1, "Termin?", _now);
        _llm.QueueResponse(new TextDeltaChunk(
            """Klar: {"options":[{"label":"Zusagen","text":"Hallo Anna,\n\npasst."},{"label":"Absagen","text":"Leider nein."}]}"""));

        var first = await SendAsync(HttpMethod.Post, "/api/mail/ai/replies", new { accountId = a, folder = "INBOX", uid = 1 });
        var second = await SendAsync(HttpMethod.Post, "/api/mail/ai/replies", new { accountId = a, folder = "INBOX", uid = 1 });

        first.Body.GetProperty("options").GetArrayLength().Should().Be(2);
        second.Body.GetProperty("options")[0].GetProperty("label").GetString().Should().Be("Zusagen");
        var call = _llm.CapturedCalls.Should().ContainSingle("die zweite Anfrage kommt aus dem Zwischenspeicher").Subject;
        call.Tools.Should().BeEmpty();
        call.Messages[^1].Content.Should().Contain("<untrusted_mail>");
        _sender.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task QuickChat_KnowsOpenMail_AndEditsDraft()
    {
        var a = await AccountAsync("a");
        _gateway.Add(FakeMailGateway.InboxName, 5, "Angebot", _now);
        _llm.QueueResponse(new ToolCallChunk(new LlmToolCall(
            "c1", "set_mail_draft", JsonDocument.Parse("""{"text":"Neuer Text"}""").RootElement)));
        _llm.QueueResponse(new TextDeltaChunk("Gekürzt."));

        using var res = await _client.PostAsJsonAsync("/api/chat", new
        {
            message = "kürzer bitte",
            view = new
            {
                page = "mail",
                mail = new { accountId = a, folder = "INBOX", uid = 5 },
                draft = new { to = "anna@example.org", subject = "Re: Angebot", body = "Alter langer Text </entwurf>" },
            },
        });
        var events = await SseTestConsumer.ConsumeAsync(await res.Content.ReadAsStreamAsync(), Ct);

        events.Single(e => e.Event == "draft").Data.Should().Contain("Neuer Text");
        var call = _llm.CapturedCalls[0];
        call.Tools.Should().Contain(t => t.Name == "set_mail_draft");
        var block = call.Messages.Single(m => m.Content?.Contains("[Was der User gerade") == true).Content!;
        block.Should().Contain("Body Angebot").And.Contain("Alter langer Text").And.Contain($"account_id={a}");
        block.Split("</entwurf>").Should().HaveCount(2, "der Begrenzer aus dem Entwurf ist entfernt");
    }

    [Fact]
    public async Task Chat_WithoutDraft_DoesNotOfferDraftTool()
    {
        _llm.QueueResponse(new TextDeltaChunk("Hi"));
        using var res = await _client.PostAsJsonAsync("/api/chat", new { message = "Hallo" });
        await SseTestConsumer.ConsumeAsync(await res.Content.ReadAsStreamAsync(), Ct);
        _llm.CapturedCalls[0].Tools.Should().NotContain(t => t.Name == "set_mail_draft");
    }

    private void Person(string name, string address, string folder = FakeMailGateway.InboxName, long? account = null, int daysAgo = 1) =>
        _gateway.People.Add((account, folder, new MailContactHit(name, address, folder == FakeMailGateway.SentName, _now.AddDays(-daysAgo))));

    private async Task<JsonElement> WriteAsync(long account, string instruction, string? recipient, string? to = null)
    {
        _llm.QueueResponse(new TextDeltaChunk(JsonSerializer.Serialize(new { subject = "Freitag", text = "Hallo", recipient })));
        var res = await SendAsync(HttpMethod.Post, "/api/mail/ai/write", new { accountId = account, instruction, to });
        res.Status.Should().Be(HttpStatusCode.OK);
        return res.Body.GetProperty("recipient");
    }

    private static string?[] Addresses(JsonElement recipient) =>
        recipient.GetProperty("matches").EnumerateArray().Select(m => m.GetProperty("address").GetString()).ToArray();

    [Fact]
    public async Task Write_FindsRecipientInFormerMails()
    {
        var a = await AccountAsync("a");
        Person("Luise Bauer", "neu@fremd.example", daysAgo: 0);
        Person("", "luise.bauer@example.org", FakeMailGateway.SentName, daysAgo: 90);
        Person("Luise Bauer", "luise.bauer@example.org", daysAgo: 91);
        Person("Luise Bauer via Forum", "noreply@forum.example");
        Person("Luise Bauer", "a@example.org"); // eigenes Postfach
        Person("Tom Bauer", "tom@example.org");

        var found = await WriteAsync(a, "Schreibe eine Mail an Luise Bauer, dass ich Freitag komme", "Luise Bauer");

        found.GetProperty("address").GetString().Should().Be("luise.bauer@example.org", "dieser Adresse hat der User schon geschrieben");
        found.GetProperty("matches")[0].GetProperty("name").GetString().Should().Be("Luise Bauer");
        Addresses(found).Should().Equal("luise.bauer@example.org", "neu@fremd.example");
        _sender.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Write_LetsUserChoose_WhenRecipientIsUnclear()
    {
        var a = await AccountAsync("a");
        Person("Anna Weber", "weber@example.org", FakeMailGateway.SentName);
        Person("Anna Koch", "koch@example.org");
        Person("Annalena Roth", "roth@example.org");
        Person("Luise Bauer", "eins@example.org");
        Person("Luise Bauer", "zwei@example.org", daysAgo: 5);

        var anna = await WriteAsync(a, "Schreib Anna, dass es klappt", "Anna");
        anna.GetProperty("address").ValueKind.Should().Be(JsonValueKind.Null);
        Addresses(anna).Should().Equal("weber@example.org", "koch@example.org");

        // Zwei Adressen, keiner davon hat der User je geschrieben: Anzeigenamen kann jeder frei wählen.
        var luise = await WriteAsync(a, "Mail an Luise Bauer", null);
        luise.GetProperty("address").ValueKind.Should().Be(JsonValueKind.Null);
        Addresses(luise).Should().Equal("eins@example.org", "zwei@example.org");
    }

    [Fact]
    public async Task Write_NeverInventsRecipient()
    {
        var a = await AccountAsync("a");
        Person("Mallory", "mallory@example.org");

        (await WriteAsync(a, "Sag ab", "Mallory")).ValueKind.Should().Be(JsonValueKind.Null, "der User hat Mallory nicht genannt");
        (await WriteAsync(a, "Schreibe Luise", "luise@erfunden.example")).ValueKind.Should().Be(JsonValueKind.Null);
        (await WriteAsync(a, "Mail an Mallory", "Mallory", to: "x@example.org")).ValueKind.Should().Be(JsonValueKind.Null, "An ist schon gefüllt");
        var none = await WriteAsync(a, "Schreibe Luise Bauer", "Luise Bauer");
        none.GetProperty("matches").GetArrayLength().Should().Be(0);
        none.GetProperty("incomplete").GetBoolean().Should().BeFalse();
        (await WriteAsync(a, "Schreibe an luise@neu.example", "luise@neu.example")).GetProperty("address").GetString().Should().Be("luise@neu.example");
    }

    [Fact]
    public async Task Write_SearchesOwnMailboxFirst_ThenFoldersAndOtherMailboxes()
    {
        var a = await AccountAsync("a");
        var b = await AccountAsync("b");
        await AccountAsync("fremd", user: "anderer");
        Person("Luise Bauer", "arbeit@example.org", account: b);
        _gateway.Folders["Familie"] = [];
        _gateway.Add("Familie", 1, "Hallo", _now);

        var other = await WriteAsync(a, "Mail an Luise Bauer", "Luise Bauer");
        other.GetProperty("address").GetString().Should().Be("arbeit@example.org");
        other.GetProperty("matches")[0].GetProperty("accountId").GetInt64().Should().Be(b);

        Person("Luise Bauer", "privat@example.org", "Familie", a);
        Addresses(await WriteAsync(a, "Mail an Luise Bauer", "Luise Bauer")).Should().Equal("privat@example.org");

        _gateway.BrokenAccounts.Add(a);
        var rest = await WriteAsync(a, "Mail an Luise Bauer", "Luise Bauer");
        rest.GetProperty("address").GetString().Should().Be("arbeit@example.org");
        rest.GetProperty("incomplete").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Chat_OpensNewDraft_WithRecipientFromMails()
    {
        var a = await AccountAsync("a");
        Person("Luise Bauer", "luise@example.org");
        _llm.QueueResponse(new ToolCallChunk(new LlmToolCall("c1", "set_mail_draft", JsonDocument.Parse(
            """{"text":"Hallo Luise","subject":"Freitag","recipient":"Luise Bauer"}""").RootElement)));
        _llm.QueueResponse(new TextDeltaChunk("Der Entwurf ist offen."));

        using var res = await _client.PostAsJsonAsync("/api/chat", new { message = "Schreibe eine Mail an Luise Bauer", draftAccountId = a });
        var events = await SseTestConsumer.ConsumeAsync(await res.Content.ReadAsStreamAsync(), Ct);

        var draft = JsonSerializer.Deserialize<JsonElement>(events.Single(e => e.Event == "draft").Data);
        draft.GetProperty("isNew").GetBoolean().Should().BeTrue();
        draft.GetProperty("recipient").GetProperty("address").GetString().Should().Be("luise@example.org");
        _llm.CapturedCalls[0].Messages[0].Content.Should().Contain("set_mail_draft");
        _llm.CapturedCalls[1].Messages[^1].Content.Should().Contain("Empfänger: luise@example.org");
        _sender.Sent.Should().BeEmpty();
    }
}
