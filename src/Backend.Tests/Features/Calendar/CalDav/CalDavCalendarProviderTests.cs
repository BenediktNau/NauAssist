using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Calendar;
using NauAssist.Backend.Features.Calendar.CalDav;
using NauAssist.Backend.Features.Calendar.Google;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Calendar.CalDav;

public sealed class CalDavCalendarProviderTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly DateTimeOffset From = DateTimeOffset.Parse("2026-12-14T00:00:00+01:00");
    private static readonly DateTimeOffset To = DateTimeOffset.Parse("2026-12-21T00:00:00+01:00");

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static (CalDavCalendarProvider Provider, FakeCalDavServer Server) Create(bool configured = true)
    {
        var server = new FakeCalDavServer();
        var settings = new FakeSettingsRepo
        {
            CalendarProvider = CalendarProviderKind.CalDav,
            CalDav = configured ? new CalDavSettings(FakeCalDavServer.Base + FakeCalDavServer.Collection, "a@example.org", "pw") : null,
        };
        var provider = new CalDavCalendarProvider(settings, new Factory(server),
            Options.Create(new AuthOptions()), Options.Create(new NetworkOptions()), Berlin,
            NullLogger<CalDavCalendarProvider>.Instance);
        return (provider, server);
    }

    private static string Cal(string body) => "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" + body + "END:VCALENDAR\r\n";

    private const string Series =
        "BEGIN:VEVENT\r\nUID:s1\r\nDTSTART;TZID=Europe/Berlin:20261214T090000\r\nDTEND;TZID=Europe/Berlin:20261214T100000\r\n" +
        "RRULE:FREQ=DAILY;COUNT=5\r\nEXDATE;TZID=Europe/Berlin:20261215T090000\r\nSUMMARY:Daily\r\nEND:VEVENT\r\n" +
        "BEGIN:VEVENT\r\nUID:s1\r\nRECURRENCE-ID;TZID=Europe/Berlin:20261216T090000\r\nDTSTART;TZID=Europe/Berlin:20261216T140000\r\n" +
        "DTEND;TZID=Europe/Berlin:20261216T150000\r\nSUMMARY:Verschoben\r\nEND:VEVENT\r\n";

    private const string Single =
        "BEGIN:VEVENT\r\nUID:e1\r\nDTSTART:20261217T120000Z\r\nDTEND:20261217T130000Z\r\nSUMMARY:Essen\r\nLOCATION:Kantine\r\nDESCRIPTION:mit Team\r\nEND:VEVENT\r\n";

    [Fact]
    public async Task GetEvents_Einzeltermin_Gemappt()
    {
        var (p, s) = Create();
        var href = s.Put("e1.ics", Cal(Single));

        var ev = (await p.GetEventsAsync(From, To, CancellationToken.None)).Single();

        ev.Id.Should().Be(CalDavCalendarProvider.EncodeId(href, null));
        ev.Title.Should().Be("Essen");
        ev.Location.Should().Be("Kantine");
        ev.Description.Should().Be("mit Team");
        ev.Start.UtcDateTime.Should().Be(new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc));
        ev.End.UtcDateTime.Should().Be(new DateTime(2026, 12, 17, 13, 0, 0, DateTimeKind.Utc));
        ev.Start.Offset.Should().Be(TimeSpan.FromHours(1));
        ev.IsAllDay.Should().BeFalse();
        ev.SeriesId.Should().BeNull();
    }

    [Fact]
    public async Task GetEvents_SerieMitExdateUndAusnahme()
    {
        var (p, s) = Create();
        var href = s.Put("s1.ics", Cal(Series));

        var events = await p.GetEventsAsync(From, To, CancellationToken.None);

        events.Select(e => (e.Title, e.Start.ToString("dd HH:mm"))).Should().Equal(
            ("Daily", "14 09:00"), ("Verschoben", "16 14:00"), ("Daily", "17 09:00"), ("Daily", "18 09:00"));
        events.Should().OnlyContain(e => e.SeriesId == CalDavCalendarProvider.EncodeId(href, null));
        events[1].Id.Should().Be(CalDavCalendarProvider.EncodeId(href, "20261216T080000Z"), "die Ausnahme behält die ursprüngliche RECURRENCE-ID");
        events.Select(e => e.Id).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task GetEvents_Ganztaegig_LokaleMitternacht()
    {
        var (p, s) = Create();
        s.Put("a.ics", Cal("BEGIN:VEVENT\r\nUID:a\r\nDTSTART;VALUE=DATE:20261220\r\nDTEND;VALUE=DATE:20261221\r\nSUMMARY:Ganz\r\nEND:VEVENT\r\n"));

        var ev = (await p.GetEventsAsync(From, To, CancellationToken.None)).Single();

        ev.IsAllDay.Should().BeTrue();
        ev.Start.Should().Be(DateTimeOffset.Parse("2026-12-20T00:00:00+01:00"));
        ev.End.Should().Be(DateTimeOffset.Parse("2026-12-21T00:00:00+01:00"));
    }

    [Fact]
    public async Task GetEvents_SortiertNachStart_UndNurImZeitraum()
    {
        var (p, s) = Create();
        s.Put("e1.ics", Cal(Single));
        s.Put("s1.ics", Cal(Series));
        s.Put("alt.ics", Cal("BEGIN:VEVENT\r\nUID:alt\r\nDTSTART:20261101T120000Z\r\nDTEND:20261101T130000Z\r\nSUMMARY:Alt\r\nEND:VEVENT\r\n"));

        var events = await p.GetEventsAsync(From, To, CancellationToken.None);

        events.Should().BeInAscendingOrder(e => e.Start);
        events.Should().NotContain(e => e.Title == "Alt");
    }

    [Fact]
    public async Task Create_SchreibtVeventMitTzid()
    {
        var (p, s) = Create();

        var id = await p.CreateEventAsync(new NewEvent("Neu", DateTimeOffset.Parse("2026-12-20T10:00:00+01:00"),
            DateTimeOffset.Parse("2026-12-20T11:00:00+01:00"), "Notiz", "Ort"), CancellationToken.None);

        var ics = s.Ics(CalDavCalendarProvider.DecodeHref(id))!;
        ics.Should().Contain("DTSTART;TZID=Europe/Berlin:20261220T100000").And.Contain("SUMMARY:Neu").And.Contain("LOCATION:Ort");
        (await p.GetEventsAsync(From, To, CancellationToken.None)).Single().Title.Should().Be("Neu");
    }

    [Fact]
    public async Task Create_Ganztaegig_ValueDate()
    {
        var (p, s) = Create();

        var id = await p.CreateEventAsync(new NewEvent("Urlaub", DateTimeOffset.Parse("2026-12-20T00:00:00+01:00"),
            DateTimeOffset.Parse("2026-12-21T00:00:00+01:00"), null, null, IsAllDay: true), CancellationToken.None);

        s.Ics(CalDavCalendarProvider.DecodeHref(id)).Should().Contain("DTSTART;VALUE=DATE:20261220");
    }

    [Fact]
    public async Task Update_Titel_PutMitIfMatch()
    {
        var (p, s) = Create();
        var href = s.Put("e1.ics", Cal(Single));

        await p.UpdateEventAsync(CalDavCalendarProvider.EncodeId(href, null), new EventUpdate(Title: "Mittag"), EventScope.Instance, CancellationToken.None);

        s.Requests.Last().Headers["If-Match"].Should().Be("\"e1\"");
        s.Ics(href).Should().Contain("SUMMARY:Mittag").And.Contain("LOCATION:Kantine");
    }

    [Theory]
    [InlineData("DTEND:20261217T130000Z")]
    [InlineData("DURATION:PT1H")]
    public async Task Update_Zeit_Verschiebt_AuchMehrfach(string end)
    {
        var (p, s) = Create();
        var href = s.Put("e1.ics", Cal(Single.Replace("DTEND:20261217T130000Z", end)));
        var id = CalDavCalendarProvider.EncodeId(href, null);

        foreach (var hour in new[] { 15, 17 })
        {
            var start = new DateTimeOffset(2026, 12, 18, hour, 0, 0, TimeSpan.FromHours(1));
            await p.UpdateEventAsync(id, new EventUpdate(Start: start, End: start.AddHours(2), IsAllDay: false),
                EventScope.Instance, CancellationToken.None);

            var ev = (await p.GetEventsAsync(From, To, CancellationToken.None)).Single();
            (ev.Start, ev.End, ev.Title).Should().Be((start, start.AddHours(2), "Essen"));
        }
        s.Ics(href).Should().NotContain("DURATION");
    }

    [Fact]
    public async Task Update_Ganztaegig_HinUndZurueck()
    {
        var (p, s) = Create();
        var id = CalDavCalendarProvider.EncodeId(s.Put("e1.ics", Cal(Single)), null);
        var day = DateTimeOffset.Parse("2026-12-19T00:00:00+01:00");

        await p.UpdateEventAsync(id, new EventUpdate(Start: day, End: day.AddDays(1), IsAllDay: true), EventScope.Instance, CancellationToken.None);
        var allDay = (await p.GetEventsAsync(From, To, CancellationToken.None)).Single();
        (allDay.Start, allDay.End, allDay.IsAllDay).Should().Be((day, day.AddDays(1), true));

        await p.UpdateEventAsync(id, new EventUpdate(Start: day.AddHours(9), End: day.AddHours(10), IsAllDay: false), EventScope.Instance, CancellationToken.None);
        var timed = (await p.GetEventsAsync(From, To, CancellationToken.None)).Single();
        (timed.Start, timed.End, timed.IsAllDay).Should().Be((day.AddHours(9), day.AddHours(10), false));
    }

    [Fact]
    public async Task Update_InstanzEinerSerie_VerschiebtNurDiese()
    {
        var (p, s) = Create();
        var href = s.Put("s1.ics", Cal(Series));
        var start = DateTimeOffset.Parse("2026-12-17T16:00:00+01:00");

        await p.UpdateEventAsync(CalDavCalendarProvider.EncodeId(href, "20261217T080000Z"),
            new EventUpdate(Start: start, End: start.AddHours(1), IsAllDay: false), EventScope.Instance, CancellationToken.None);

        (await p.GetEventsAsync(From, To, CancellationToken.None)).Select(e => e.Start.ToString("dd HH:mm"))
            .Should().Equal("14 09:00", "16 14:00", "17 16:00", "18 09:00");
    }

    [Fact]
    public async Task Update_Instanz_LegtAusnahmeAn()
    {
        var (p, s) = Create();
        var href = s.Put("s1.ics", Cal(Series));

        await p.UpdateEventAsync(CalDavCalendarProvider.EncodeId(href, "20261217T080000Z"), new EventUpdate(Title: "Nur heute"), EventScope.Instance, CancellationToken.None);

        var events = await p.GetEventsAsync(From, To, CancellationToken.None);
        events.Single(e => e.Start.Day == 17).Title.Should().Be("Nur heute");
        events.Single(e => e.Start.Day == 18).Title.Should().Be("Daily");
    }

    [Fact]
    public async Task Update_SerieScope_AendertMaster()
    {
        var (p, s) = Create();
        var href = s.Put("s1.ics", Cal(Series));

        await p.UpdateEventAsync(CalDavCalendarProvider.EncodeId(href, "20261217T080000Z"), new EventUpdate(Title: "Täglich"), EventScope.Series, CancellationToken.None);

        var events = await p.GetEventsAsync(From, To, CancellationToken.None);
        events.Where(e => e.Start.Day != 16).Should().OnlyContain(e => e.Title == "Täglich");
    }

    [Fact]
    public async Task Delete_Einzeltermin_Delete()
    {
        var (p, s) = Create();
        var href = s.Put("e1.ics", Cal(Single));

        await p.DeleteEventAsync(CalDavCalendarProvider.EncodeId(href, null), EventScope.Instance, CancellationToken.None);

        s.Exists(href).Should().BeFalse();
    }

    [Fact]
    public async Task Delete_InstanzEinerSerie_SetztExdate()
    {
        var (p, s) = Create();
        var href = s.Put("s1.ics", Cal(Series));

        await p.DeleteEventAsync(CalDavCalendarProvider.EncodeId(href, "20261217T080000Z"), EventScope.Instance, CancellationToken.None);

        s.Exists(href).Should().BeTrue();
        var days = (await p.GetEventsAsync(From, To, CancellationToken.None)).Select(e => e.Start.Day);
        days.Should().Equal(14, 16, 18);
    }

    [Fact]
    public async Task Delete_VerschobeneAusnahme_Entfernt()
    {
        var (p, s) = Create();
        var href = s.Put("s1.ics", Cal(Series));

        await p.DeleteEventAsync(CalDavCalendarProvider.EncodeId(href, "20261216T080000Z"), EventScope.Instance, CancellationToken.None);

        (await p.GetEventsAsync(From, To, CancellationToken.None)).Select(e => e.Start.Day).Should().Equal(14, 17, 18);
    }

    [Fact]
    public async Task Delete_SerieScope_LoeschtRessource()
    {
        var (p, s) = Create();
        var href = s.Put("s1.ics", Cal(Series));

        await p.DeleteEventAsync(CalDavCalendarProvider.EncodeId(href, "20261217T080000Z"), EventScope.Series, CancellationToken.None);

        s.Exists(href).Should().BeFalse();
    }

    [Fact]
    public async Task NichtKonfiguriert_WirftNotAuthenticated()
    {
        var (p, _) = Create(configured: false);

        var act = () => p.GetEventsAsync(From, To, CancellationToken.None);

        await act.Should().ThrowAsync<NotAuthenticatedException>();
    }

    [Fact]
    public async Task Ids_SindOpak_OhneSchraegstrichUndRaute()
    {
        var (p, s) = Create();
        s.Put("s1.ics", Cal(Series));

        var ids = (await p.GetEventsAsync(From, To, CancellationToken.None)).Select(e => e.Id);

        ids.Should().OnlyContain(id => !id.Contains('/') && !id.Contains('#') && !id.Contains('%'));
    }

    [Theory]
    [InlineData("https://evil.example/x.ics")]
    [InlineData("//evil.example/x.ics")]
    [InlineData("/andere/collection/x.ics")]
    public async Task Id_AusserhalbDerCollection_WirdAbgelehnt(string href)
    {
        var (p, s) = Create();

        var act = () => p.DeleteEventAsync(CalDavCalendarProvider.EncodeId(href, null), EventScope.Series, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        s.Requests.Should().BeEmpty("weder Zugangsdaten noch Anfragen dürfen an fremde Ziele gehen");
    }

    [Fact]
    public async Task Id_Unsinn_WirdAbgelehnt()
    {
        var (p, _) = Create();

        var act = () => p.DeleteEventAsync("kein-base64-!!", EventScope.Series, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Create_SchreibtVtimezone()
    {
        var (p, s) = Create();

        var id = await p.CreateEventAsync(new NewEvent("Neu", DateTimeOffset.Parse("2026-12-20T10:00:00+01:00"),
            DateTimeOffset.Parse("2026-12-20T11:00:00+01:00"), null, null), CancellationToken.None);

        s.Ics(CalDavCalendarProvider.DecodeHref(id)).Should().Contain("BEGIN:VTIMEZONE").And.Contain("TZID:Europe/Berlin");
    }

    [Fact]
    public async Task GetEvents_FloatingZeit_AlsLokaleZeit()
    {
        var (p, s) = Create();
        s.Put("f.ics", Cal("BEGIN:VEVENT\r\nUID:f\r\nDTSTART:20261217T100000\r\nDTEND:20261217T110000\r\nSUMMARY:Floating\r\nEND:VEVENT\r\n"));

        var ev = (await p.GetEventsAsync(From, To, CancellationToken.None)).Single();

        ev.Start.Should().Be(DateTimeOffset.Parse("2026-12-17T10:00:00+01:00"));
        ev.End.Should().Be(DateTimeOffset.Parse("2026-12-17T11:00:00+01:00"));
    }

    [Fact]
    public async Task Update_UnbekannterTermin_NotFound()
    {
        var (p, _) = Create();

        var act = () => p.UpdateEventAsync(CalDavCalendarProvider.EncodeId(FakeCalDavServer.Collection + "weg.ics", null),
            new EventUpdate(Title: "x"), EventScope.Instance, CancellationToken.None);

        await act.Should().ThrowAsync<CalendarEventNotFoundException>();
    }

    [Fact]
    public async Task Update_EtagKonflikt_Conflict()
    {
        var (p, s) = Create();
        var href = s.Put("e1.ics", Cal(Single));
        s.ForcePutStatus = System.Net.HttpStatusCode.PreconditionFailed;

        var act = () => p.UpdateEventAsync(CalDavCalendarProvider.EncodeId(href, null),
            new EventUpdate(Title: "x"), EventScope.Instance, CancellationToken.None);

        await act.Should().ThrowAsync<CalendarConflictException>();
    }
}
