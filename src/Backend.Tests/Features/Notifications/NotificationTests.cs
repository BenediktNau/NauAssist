using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.Calendar;
using NauAssist.Backend.Features.Events;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Mail.Client;
using NauAssist.Backend.Features.Mail.Rules;
using NauAssist.Backend.Features.Notifications;
using NauAssist.Backend.Features.WatchJobs.Notify;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Notifications;

public sealed class NotificationTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly TestAppFactory _factory = new();
    private readonly FakeMailGateway _gateway = new();
    private readonly FakeCalendarProvider _calendar = new();
    private readonly Recorder _webPush = new("webpush");
    private readonly Recorder _pushover = new("pushover");
    private readonly WebApplicationFactory<Program> _app;
    private readonly HttpClient _client;
    private readonly ProactiveEventBroker.Subscription _live;

    /// <summary>Montag, 10:00 Uhr in Berlin.</summary>
    private DateTimeOffset _now = DateTimeOffset.Parse("2026-12-28T09:00:00Z");

    public NotificationTests()
    {
        _app = _factory.WithWebHostBuilder(b => b.ConfigureServices(svc =>
        {
            svc.AddSingleton<IMailClientGateway>(_gateway);
            svc.AddSingleton<ICalendarProvider>(_calendar);
            svc.AddSingleton<INotificationChannel>(_webPush);
            svc.AddSingleton<INotificationChannel>(_pushover);
            svc.AddSingleton<Func<DateTimeOffset>>(_ => () => _now);
        }));
        _client = _app.CreateClient();
        _live = _app.Services.GetRequiredService<ProactiveEventBroker>().Subscribe(DefaultUser.Id);
    }

    public void Dispose()
    {
        _live.Dispose();
        _client.Dispose();
        _app.Dispose();
        _factory.Dispose();
    }

    private Task TickAsync() => _app.Services.GetRequiredService<NotificationScheduler>().RunTickAsync(Ct);

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        using var scope = _app.Services.CreateScope();
        return await work(scope.ServiceProvider);
    }

    private async Task<long> AccountAsync() => (await InScopeAsync(sp => sp.GetRequiredService<SourceAccountRepository>().AddAsync(
        "imap", "privat",
        """{"imapHost":"imap.example.org","smtpHost":"smtp.example.org","username":"me@example.org","password":"x"}""",
        [], _now.AddDays(-30), Ct))).Id;

    private async Task PreferAsync(object value) =>
        (await _client.PutAsJsonAsync("/api/settings/notifications", value)).StatusCode.Should().Be(HttpStatusCode.NoContent);

    [Fact]
    public async Task Preferences_HaveDefaults_AndRejectUnknownValues()
    {
        (await _client.GetFromJsonAsync<NotificationPreferences>("/api/settings/notifications")).Should().Be(new NotificationPreferences("personal", 15, true, false));

        await PreferAsync(new { mail = "all", eventMinutes = (int?)null, allDayEvents = false, pushover = true });
        (await _client.GetFromJsonAsync<NotificationPreferences>("/api/settings/notifications")).Should().Be(new NotificationPreferences("all", null, false, true));

        (await _client.PutAsJsonAsync("/api/settings/notifications", new { mail = "laut", eventMinutes = 15 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _client.PutAsJsonAsync("/api/settings/notifications", new { mail = "all", eventMinutes = 7 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task NewMail_IsAnnouncedOnce_ExistingMailNever()
    {
        var account = await AccountAsync();
        _gateway.Add("INBOX", 1, "Alt", _now.AddMinutes(-5));
        await TickAsync();
        _webPush.Sent.Should().BeEmpty();

        _gateway.Add("INBOX", 2, "Hallo", _now);
        _gateway.Add("INBOX", 3, "Angebote", _now, automated: true);
        await TickAsync();
        await TickAsync();

        _webPush.Sent.Should().ContainSingle().Which.Should().Be(new WatchNotification(
            "Anna", "Hallo", $"/?mail={account}%7CINBOX%7C2", $"mail-{account}-2"));
        _pushover.Sent.Should().BeEmpty();
        _live.Reader.TryRead(out var live).Should().BeTrue();
        live!.EventName.Should().Be("mail_new");
        JsonSerializer.Deserialize<JsonElement>(live.DataJson).GetProperty("body").GetString().Should().Be("Hallo");
    }

    [Fact]
    public async Task NewMail_RespectsRulesAndChoice()
    {
        await AccountAsync();
        await TickAsync();
        await InScopeAsync(sp => sp.GetRequiredService<MailRuleRepository>().CreateAsync(
            "Shop", null, null, new MailRuleConditions("shop@example.org", null, null, null),
            new MailRuleActions("Shop", false, null, null), _now.AddDays(-1), Ct));
        await PreferAsync(new { mail = "all", eventMinutes = 15, allDayEvents = true, pushover = true });

        _gateway.Add("INBOX", 5, "Bestellung", _now, from: "shop@example.org");
        _gateway.Add("INBOX", 6, "Newsletter", _now, automated: true);
        _gateway.Add("INBOX", 7, "Von gestern", _now.AddDays(-1));
        await TickAsync();
        _webPush.Sent.Select(n => n.Body).Should().Equal("Newsletter");
        _pushover.Sent.Should().HaveCount(1);

        await PreferAsync(new { mail = "off", eventMinutes = 15, allDayEvents = true, pushover = false });
        _gateway.Add("INBOX", 8, "Still", _now);
        await TickAsync();
        _webPush.Sent.Should().HaveCount(1);
    }

    [Fact]
    public async Task ManyMails_BecomeOneNotification()
    {
        await AccountAsync();
        await TickAsync();
        for (uint i = 1; i <= 5; i++) _gateway.Add("INBOX", i, $"Mail {i}", _now);
        await TickAsync();
        _webPush.Sent.Should().ContainSingle().Which.Title.Should().Be("5 neue Mails");
    }

    [Fact]
    public async Task RejectedLogin_IsNotRetriedEveryMinute_AndDoesNotStopReminders()
    {
        _gateway.RejectedLogins.Add(await AccountAsync());
        _calendar.Seed(new CalendarEvent("a", "Zahnarzt", _now.AddMinutes(10), _now.AddMinutes(40), null, "Praxis"));
        await TickAsync();
        _webPush.Sent.Should().ContainSingle().Which.Title.Should().Be("Zahnarzt");

        _gateway.RejectedLogins.Clear();
        await TickAsync();
        (await InScopeAsync(sp => sp.GetRequiredService<SourceCursorRepository>().GetAsync("mail-notify", 1, Ct))).Should().BeNull();
    }

    [Fact]
    public async Task LostConnection_IsRetriedTheNextMinute()
    {
        var account = await AccountAsync();
        await TickAsync();
        _gateway.Add("INBOX", 1, "Hallo", _now);
        _gateway.BrokenAccounts.Add(account);
        await TickAsync();
        _webPush.Sent.Should().BeEmpty();

        _gateway.BrokenAccounts.Clear();
        await TickAsync();
        _webPush.Sent.Should().ContainSingle().Which.Body.Should().Be("Hallo");
    }

    [Fact]
    public async Task Event_RemindsOnceBeforeStart()
    {
        _calendar.Seed(
            new CalendarEvent("a", "Zahnarzt", _now.AddMinutes(30), _now.AddMinutes(60), null, "Praxis"),
            new CalendarEvent("b", "Läuft schon", _now.AddMinutes(-10), _now.AddMinutes(60), null, null));
        await TickAsync();
        _webPush.Sent.Should().BeEmpty();

        _now = _now.AddMinutes(15);
        await TickAsync();
        _now = _now.AddMinutes(1);
        await TickAsync();

        var sent = _webPush.Sent.Should().ContainSingle().Subject;
        (sent.Title, sent.Body, sent.Url, sent.ValidFor).Should().Be(
            ("Zahnarzt", "In 15 Minuten, 10:30 Uhr · Praxis", "/?day=2026-12-28", TimeSpan.FromMinutes(15)));
    }

    [Fact]
    public async Task Event_MovedAtTheLastMinute_StaysSilent()
    {
        _calendar.Seed(new CalendarEvent("a", "Zahnarzt", _now.AddMinutes(16), _now.AddMinutes(60), null, null));
        await TickAsync(); // liegt jetzt im Zwischenspeicher
        await _calendar.DeleteEventAsync("a", EventScope.Instance, Ct);
        _now = _now.AddMinutes(2);
        await TickAsync();
        _webPush.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task AllDayEvent_RemindsTheEveningBefore()
    {
        var tomorrow = DateTimeOffset.Parse("2026-12-29T00:00:00+01:00");
        _calendar.Seed(new CalendarEvent("g", "Geburtstag Luise", tomorrow, tomorrow.AddDays(1), null, null, IsAllDay: true));
        _now = DateTimeOffset.Parse("2026-12-28T17:59:00+01:00");
        await TickAsync();
        _webPush.Sent.Should().BeEmpty();

        _now = _now.AddMinutes(1);
        await TickAsync();
        await TickAsync();
        _webPush.Sent.Should().ContainSingle().Which.Body.Should().Be("Morgen, ganztägig");
    }

    [Fact]
    public async Task NobodyReachable_LeavesMailboxAlone()
    {
        await AccountAsync();
        _live.Dispose();
        // Pushover gewünscht, aber ohne Zugangsdaten: zählt nicht als erreichbar.
        await PreferAsync(new { mail = "all", eventMinutes = 15, allDayEvents = true, pushover = true });
        await TickAsync();
        (await InScopeAsync(sp => sp.GetRequiredService<SourceCursorRepository>().GetAsync("mail-notify", 1, Ct))).Should().BeNull();
    }

    private sealed class Recorder(string name) : INotificationChannel
    {
        public List<WatchNotification> Sent { get; } = [];
        public string Name => name;

        public Task<bool> SendAsync(WatchNotification notification, CancellationToken ct)
        {
            Sent.Add(notification);
            return Task.FromResult(true);
        }
    }
}
