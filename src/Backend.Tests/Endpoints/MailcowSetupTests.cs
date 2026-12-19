using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Endpoints;

/// <summary>Mailcow-Konto: ein Formular richtet IMAP und CalDAV ein – beides oder nichts.</summary>
public sealed class MailcowSetupTests : IDisposable
{
    private sealed class FakeImap : IImapProbe
    {
        public bool Fail { get; set; }
        public List<ImapCredentials> Calls { get; } = [];
        public Task<IReadOnlyList<string>> ListFoldersAsync(ImapCredentials creds, CancellationToken ct)
        {
            Calls.Add(creds);
            if (Fail) throw new MailKit.Security.AuthenticationException("Authentication failed.");
            return Task.FromResult<IReadOnlyList<string>>(["INBOX"]);
        }
    }

    private readonly TestAppFactory _app = new();
    private readonly FakeImap _imap = new();
    private readonly FakeCalDavServer _dav = new();
    private readonly WebApplicationFactory<Program> _derived;

    public MailcowSetupTests()
    {
        _derived = _app.WithWebHostBuilder(b => b.ConfigureTestServices(svc =>
        {
            svc.AddSingleton<IImapProbe>(_imap);
            svc.AddHttpClient(LlmHttp.TrustedClientName).ConfigurePrimaryHttpMessageHandler(() => _dav);
            svc.AddHttpClient(LlmHttp.GuardedClientName).ConfigurePrimaryHttpMessageHandler(() => _dav);
        }));
    }

    public void Dispose()
    {
        _derived.Dispose();
        _app.Dispose();
    }

    private Task<HttpResponseMessage> Post(string password = "pw") =>
        _derived.CreateClient().PostAsJsonAsync("/api/setup/mailcow",
            new { server = "mail.example", email = "a@example.org", password });

    private async Task<(IReadOnlyList<SourceAccount> Imap, CalDavSettings? CalDav, CalendarProviderKind Provider)> Stored()
    {
        using var scope = _derived.Services.CreateScope();
        var accounts = scope.ServiceProvider.GetRequiredService<SourceAccountRepository>();
        var settings = scope.ServiceProvider.GetRequiredService<IAppSettingsRepository>();
        return (await accounts.ListAsync("imap", CancellationToken.None),
            await settings.GetCalDavAsync(CancellationToken.None),
            await settings.GetCalendarProviderAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Mailcow_Erfolg_LegtImapUndCalDavAn()
    {
        var res = await Post();

        res.StatusCode.Should().Be(HttpStatusCode.OK);
        _imap.Calls.Single().ImapHost.Should().Be("mail.example");
        _dav.Requests.Single().Path.Should().Be("/SOGo/dav/a@example.org/Calendar/");
        var (imap, calDav, provider) = await Stored();
        var creds = ImapCredentials.Parse(imap.Single().CredentialsJson);
        creds.ImapHost.Should().Be("mail.example");
        creds.ImapPort.Should().Be(993);
        creds.SmtpHost.Should().Be("mail.example");
        creds.SmtpPort.Should().Be(587);
        creds.Username.Should().Be("a@example.org");
        imap.Single().Allowlist.Should().Equal("INBOX");
        calDav.Should().Be(new CalDavSettings(FakeCalDavServer.Base + FakeCalDavServer.Collection, "a@example.org", "pw"));
        provider.Should().Be(CalendarProviderKind.CalDav);
    }

    [Fact]
    public async Task Mailcow_ImapFalsch_NichtsGespeichert_PartMail()
    {
        _imap.Fail = true;

        var res = await Post();

        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("part").GetString().Should().Be("mail");
        var (imap, calDav, provider) = await Stored();
        imap.Should().BeEmpty();
        calDav.Should().BeNull();
        provider.Should().Be(CalendarProviderKind.Google);
    }

    [Fact]
    public async Task Mailcow_KalenderNichtGefunden_NichtsGespeichert_PartCalendar()
    {
        _dav.Calendars.Clear();

        var res = await Post();

        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("part").GetString().Should().Be("calendar");
        var (imap, calDav, _) = await Stored();
        imap.Should().BeEmpty();
        calDav.Should().BeNull();
    }

    [Fact]
    public async Task Mailcow_KalenderPasswortFalsch_PartCalendar()
    {
        _dav.ForceStatus = HttpStatusCode.Unauthorized;

        var res = await Post();

        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("part").GetString().Should().Be("calendar");
        (await Stored()).Imap.Should().BeEmpty();
    }

    [Fact]
    public async Task Mailcow_Zweimal_KeinDoppeltesImapKonto()
    {
        (await Post("pw")).EnsureSuccessStatusCode();
        (await Post("neu")).EnsureSuccessStatusCode();

        var (imap, calDav, _) = await Stored();
        imap.Should().ContainSingle();
        ImapCredentials.Parse(imap.Single().CredentialsJson).Password.Should().Be("neu");
        calDav!.Password.Should().Be("neu");
    }

    [Theory]
    [InlineData("", "a@example.org")]
    [InlineData("mail.example/pfad", "a@example.org")]
    [InlineData("mail.example", "keine-mail")]
    public async Task Mailcow_UngueltigeEingaben_400(string server, string email)
    {
        var res = await _derived.CreateClient().PostAsJsonAsync("/api/setup/mailcow", new { server, email, password = "pw" });

        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _imap.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Mailcow_ServerMitHttps_WirdBereinigt()
    {
        var res = await _derived.CreateClient().PostAsJsonAsync("/api/setup/mailcow",
            new { server = "https://mail.example/", email = "a@example.org", password = "pw" });

        res.StatusCode.Should().Be(HttpStatusCode.OK);
        _imap.Calls.Single().ImapHost.Should().Be("mail.example");
    }

    [Fact]
    public async Task SetupStatus_EnthaeltKalenderUndMail()
    {
        var client = _derived.CreateClient();
        var before = await client.GetFromJsonAsync<JsonElement>("/api/setup/status");
        before.GetProperty("calendarProvider").GetString().Should().Be("google");
        before.GetProperty("calendarConnected").GetBoolean().Should().BeFalse();
        before.GetProperty("mailConfigured").GetBoolean().Should().BeFalse();

        (await Post()).EnsureSuccessStatusCode();

        var after = await client.GetFromJsonAsync<JsonElement>("/api/setup/status");
        after.GetProperty("calendarProvider").GetString().Should().Be("caldav");
        after.GetProperty("calendarConnected").GetBoolean().Should().BeTrue();
        after.GetProperty("mailConfigured").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task CalendarProvider_ZurueckAufGoogle_BehältCalDavDaten()
    {
        (await Post()).EnsureSuccessStatusCode();

        var res = await _derived.CreateClient().PutAsJsonAsync("/api/settings/calendar/provider", new { provider = "google" });

        res.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var (_, calDav, provider) = await Stored();
        provider.Should().Be(CalendarProviderKind.Google);
        calDav.Should().NotBeNull();
    }

    [Fact]
    public async Task CalendarProvider_EigeneCalDavAdresse_PrueftUndSpeichert()
    {
        var res = await _derived.CreateClient().PutAsJsonAsync("/api/settings/calendar/provider", new
        {
            provider = "caldav",
            url = FakeCalDavServer.Base + FakeCalDavServer.Collection,
            username = "u",
            password = "pw",
        });

        res.StatusCode.Should().Be(HttpStatusCode.NoContent);
        _dav.Requests.Single().Method.Method.Should().Be("REPORT");
        (await Stored()).CalDav.Should().Be(new CalDavSettings(FakeCalDavServer.Base + FakeCalDavServer.Collection, "u", "pw"));
    }

    [Fact]
    public async Task CalendarProvider_CalDavPasswortLeer_BehältGespeichertes()
    {
        (await Post("altpw")).EnsureSuccessStatusCode();

        var res = await _derived.CreateClient().PutAsJsonAsync("/api/settings/calendar/provider", new
        {
            provider = "caldav",
            url = FakeCalDavServer.Base + FakeCalDavServer.Collection,
            username = "a@example.org",
            password = (string?)null,
        });

        res.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Stored()).CalDav!.Password.Should().Be("altpw");
    }

    [Fact]
    public async Task CalendarProvider_CalDav401_400OhneSpeichern()
    {
        _dav.ForceStatus = HttpStatusCode.Unauthorized;

        var res = await _derived.CreateClient().PutAsJsonAsync("/api/settings/calendar/provider", new
        {
            provider = "caldav", url = FakeCalDavServer.Base + FakeCalDavServer.Collection, username = "u", password = "x",
        });

        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Stored()).CalDav.Should().BeNull();
    }

    [Fact]
    public async Task CalendarProvider_AndererHostOhnePasswort_SendetGespeichertesNicht()
    {
        (await Post("geheim")).EnsureSuccessStatusCode();
        var before = _dav.Hosts.Count;

        var res = await _derived.CreateClient().PutAsJsonAsync("/api/settings/calendar/provider", new
        {
            provider = "caldav", url = "https://anderer.example/cal/", username = "a@example.org", password = (string?)null,
        });

        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _dav.Hosts.Skip(before).Should().NotContain("anderer.example");
    }

    [Fact]
    public async Task SetupStatus_WhatsApp_NachKonto()
    {
        var client = _derived.CreateClient();
        (await client.GetFromJsonAsync<JsonElement>("/api/setup/status"))
            .GetProperty("whatsAppConnected").GetBoolean().Should().BeFalse();

        using (var scope = _derived.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<SourceAccountRepository>().AddAsync(
                "whatsapp", "WA", "{\"sessionId\":\"s1\"}", [], DateTimeOffset.UtcNow, CancellationToken.None);
        }

        (await client.GetFromJsonAsync<JsonElement>("/api/setup/status"))
            .GetProperty("whatsAppConnected").GetBoolean().Should().BeTrue();
    }
}
