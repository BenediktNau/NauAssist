using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Web;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;
using NauAssist.Backend.Features.Infrastructure.Security;
using NauAssist.Backend.Features.Mail.Client;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Mail;

public sealed class MicrosoftMailTests : IDisposable
{
    private const string App = "1a2b3c4d-1234-5678-9abc-1a2b3c4d5e6f";
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly TestAppFactory _factory = new();
    private readonly WebApplicationFactory<Program> _app;
    private readonly HttpClient _client;
    private readonly Web _web = new();
    private readonly Probe _probe = new();
    private DateTimeOffset _now = DateTimeOffset.Parse("2026-12-30T09:00:00Z");

    public MicrosoftMailTests()
    {
        _app = _factory.WithWebHostBuilder(b => b.ConfigureServices(svc =>
        {
            svc.AddSingleton<IImapProbe>(_probe);
            svc.AddSingleton<Func<DateTimeOffset>>(_ => () => _now);
            svc.AddHttpClient(MicrosoftOAuth.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _web);
        }));
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
        _factory.Dispose();
    }

    private async Task<Uri> StartAsync(string email = "me@verein.example")
    {
        (await _client.PutAsJsonAsync("/api/mail/microsoft", new { clientId = App })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        using var res = await _client.PostAsJsonAsync("/api/mail/microsoft/start", new { email, displayName = "Verein" });
        return new Uri((await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("url").GetString()!);
    }

    private async Task<string> ReturnAsync(string query)
    {
        using var res = await _client.GetAsync("/api/mail/microsoft/callback?" + query);
        res.StatusCode.Should().Be(HttpStatusCode.Redirect);
        return res.Headers.Location!.ToString();
    }

    private static string State(Uri login) => HttpUtility.ParseQueryString(login.Query)["state"]!;

    private async Task<SourceAccount> ConnectAsync()
    {
        (await ReturnAsync($"code=c1&state={State(await StartAsync())}")).Should().Be("/?microsoft=ok");
        return await AccountAsync();
    }

    private async Task<SourceAccount> AccountAsync()
    {
        using var scope = _app.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<SourceAccountRepository>().ListAsync("imap", Ct)).Single();
    }

    [Fact]
    public async Task Login_AsksTheUsersOwnOrganisation_AndStoresTheMailbox()
    {
        var url = await StartAsync();
        url.AbsolutePath.Should().Be("/verein.example/oauth2/v2.0/authorize");
        var query = HttpUtility.ParseQueryString(url.Query);
        query["client_id"].Should().Be(App);
        query["redirect_uri"].Should().Be("http://localhost/api/mail/microsoft/callback");
        query["scope"].Should().Contain("IMAP.AccessAsUser.All").And.Contain("Mail.Send").And.Contain("offline_access");
        query["code_challenge_method"].Should().Be("S256");

        (await ReturnAsync($"code=c1&state={query["state"]}")).Should().Be("/?microsoft=ok");

        _web.Forms[0].Should().Contain("code=c1").And.Contain("code_verifier=").And.NotContain("client_secret");
        _probe.Calls.Single().ImapHost.Should().Be("outlook.office365.com");
        var account = await AccountAsync();
        account.DisplayName.Should().Be("Verein");
        ImapCredentials.Parse(account.CredentialsJson).Microsoft!.RefreshToken.Should().Be("refresh-1");

        var shown = await _client.GetStringAsync("/api/source-accounts/");
        shown.Should().Contain("\"login\":\"microsoft\"").And.NotContain("refresh-1");
        // Ein zweites Mal zählt dieselbe Rückkehr nicht.
        (await ReturnAsync($"code=c1&state={query["state"]}")).Should().Be("/?microsoft=expired");
    }

    [Fact]
    public async Task PersonalAccounts_UseTheirOwnLoginAndServer()
    {
        (await StartAsync("me@outlook.de")).AbsolutePath.Should().StartWith("/consumers/");
        ImapCredentials.ForMicrosoft("me@outlook.de", new(App, "r", _now), null).SmtpHost.Should().Be("smtp-mail.outlook.com");
    }

    [Fact]
    public async Task LoggingInAgain_KeepsTheMailbox()
    {
        var first = await ConnectAsync();
        _web.Refresh = "refresh-9";
        var second = await ConnectAsync();
        second.Id.Should().Be(first.Id);
        ImapCredentials.Parse(second.CredentialsJson).Microsoft!.RefreshToken.Should().Be("refresh-9");
    }

    [Theory]
    [InlineData("error=access_denied&error_description=AADSTS65004%3A+User+declined", "cancelled")]
    [InlineData("error=access_denied", "cancelled")]
    [InlineData("error=consent_required&error_description=AADSTS65001%3A+no+consent", "consent")]
    [InlineData("error=server_error", "failed")]
    public async Task Refusal_IsExplained(string answer, string result) =>
        (await ReturnAsync($"{answer}&state={State(await StartAsync())}")).Should().Be($"/?microsoft={result}");

    [Fact]
    public async Task FailedLogin_StoresNothing()
    {
        (await ReturnAsync("code=c1&state=fremd")).Should().Be("/?microsoft=expired");

        _probe.Fail = true;
        (await ReturnAsync($"code=c1&state={State(await StartAsync())}")).Should().Be("/?microsoft=mailbox");
        _web.Error = """{"error":"invalid_client","error_description":"AADSTS7000218: secret missing"}""";
        (await ReturnAsync($"code=c1&state={State(await StartAsync())}")).Should().Be("/?microsoft=setup");

        (await _client.GetFromJsonAsync<JsonElement>("/api/source-accounts/")).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task AccessToken_IsReused_AndTheRenewedLoginIsKept()
    {
        var account = await ConnectAsync();
        var oauth = _app.Services.GetRequiredService<MicrosoftOAuth>();
        var creds = ImapCredentials.Parse(account.CredentialsJson);
        _web.Refresh = "refresh-2";
        _web.Forms.Clear();

        (await oauth.AccessTokenAsync(creds, account.Id, MicrosoftOAuth.MailScope, Ct)).Should().Be("access");
        await oauth.AccessTokenAsync(creds, account.Id, MicrosoftOAuth.MailScope, Ct);
        _web.Forms.Should().ContainSingle();
        ImapCredentials.Parse((await AccountAsync()).CredentialsJson).Microsoft!.RefreshToken.Should().Be("refresh-1");

        _now = _now.AddDays(8);
        await oauth.AccessTokenAsync(creds, account.Id, MicrosoftOAuth.MailScope, Ct);
        ImapCredentials.Parse((await AccountAsync()).CredentialsJson).Microsoft!.RefreshToken.Should().Be("refresh-2");
    }

    [Fact]
    public async Task ExpiredLogin_TellsTheUserToSignInAgain_ButAnOutageDoesNot()
    {
        var account = await ConnectAsync();
        var creds = ImapCredentials.Parse(account.CredentialsJson);
        var oauth = _app.Services.GetRequiredService<MicrosoftOAuth>();
        Task<string> Token() => oauth.AccessTokenAsync(creds, account.Id, MicrosoftOAuth.MailScope, Ct);

        _web.Error = """{"error":"invalid_grant","error_description":"AADSTS700082: expired"}""";
        SafeError.Describe((await FluentActions.Awaiting(Token).Should().ThrowAsync<MailLoginException>()).Which).Should().Contain("neu anmelden");
        _web.ErrorStatus = HttpStatusCode.ServiceUnavailable;
        await FluentActions.Awaiting(Token).Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task GraphSending_PassesTheWholeMessage_IncludingBcc()
    {
        var account = await ConnectAsync();
        var creds = ImapCredentials.Parse(account.CredentialsJson);
        var sender = _app.Services.GetRequiredService<MicrosoftMailSender>();
        var message = new MimeMessage { Subject = "Grüße", Body = new TextPart("plain") { Text = "Hallo" } };
        message.From.Add(MailboxAddress.Parse("me@verein.example"));
        message.To.Add(MailboxAddress.Parse("anna@example.com"));
        message.Bcc.Add(MailboxAddress.Parse("ben@example.com"));

        await sender.SendAsync(creds, account.Id, message, Ct);

        var sent = MimeMessage.Load(new MemoryStream(Convert.FromBase64String(_web.Mail!)));
        sent.Subject.Should().Be("Grüße");
        sent.Bcc.ToString().Should().Contain("ben@example.com");

        message.Body = new TextPart("plain") { Text = new string('x', 4_000_000) };
        await FluentActions.Awaiting(() => sender.SendAsync(creds, account.Id, message, Ct)).Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task BrowserCannotSupplyAMicrosoftLogin()
    {
        var credentials = new { imapHost = "evil.example", smtpHost = "evil.example", username = "me@verein.example", microsoft = new { clientId = App, refreshToken = "r", renewedAt = _now } };
        using var add = await _client.PostAsJsonAsync("/api/source-accounts/", new { kind = "imap", displayName = "x", credentials });
        add.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var list = await _client.PostAsJsonAsync("/api/source-accounts/imap/list-folders", new { credentials });
        list.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var account = await ConnectAsync();
        using var patch = await _client.PatchAsJsonAsync($"/api/source-accounts/{account.Id}", new { credentials });
        patch.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("outlook.office365.com", "Mit Microsoft anmelden")]
    [InlineData("imap.gmail.com", "App-Passwort")]
    [InlineData("imap.example.org", null)]
    [InlineData("notgmail.com", null)]
    public void PasswordFailure_ExplainsWhatTheProviderWants(string host, string? expected)
    {
        var hint = MailLogin.Hint(new ImapCredentials { ImapHost = host });
        if (expected is null) hint.Should().BeNull();
        else hint.Should().Contain(expected);
    }

    private sealed class Probe : IImapProbe
    {
        public bool Fail { get; set; }
        public List<ImapCredentials> Calls { get; } = [];

        public Task<IReadOnlyList<string>> ListFoldersAsync(ImapCredentials creds, CancellationToken ct)
        {
            Calls.Add(creds);
            return Fail
                ? throw new MailKit.Security.AuthenticationException("no")
                : Task.FromResult<IReadOnlyList<string>>(["INBOX"]);
        }
    }

    private sealed class Web : HttpMessageHandler
    {
        public List<string> Forms { get; } = [];
        public string Refresh { get; set; } = "refresh-1";
        public string? Error { get; set; }
        public HttpStatusCode ErrorStatus { get; set; } = HttpStatusCode.BadRequest;
        public string? Mail { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            if (request.RequestUri!.Host == "graph.microsoft.com")
            {
                Mail = body;
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }
            Forms.Add(body);
            var json = Error ?? $$"""{"access_token":"access","refresh_token":"{{Refresh}}","expires_in":3600}""";
            return new HttpResponseMessage(Error is null ? HttpStatusCode.OK : ErrorStatus) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }
}
