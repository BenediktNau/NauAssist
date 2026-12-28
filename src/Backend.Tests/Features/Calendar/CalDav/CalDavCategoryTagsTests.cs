using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Calendar;
using NauAssist.Backend.Features.Calendar.CalDav;
using NauAssist.Backend.Features.Calendar.Categories;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Calendar.CalDav;

public sealed class CalDavCategoryTagsTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly DateTimeOffset From = DateTimeOffset.Parse("2026-12-14T00:00:00+01:00");
    private static readonly DateTimeOffset To = DateTimeOffset.Parse("2026-12-21T00:00:00+01:00");

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static (CalDavCalendarProvider Provider, FakeCalDavServer Server) Create()
    {
        var server = new FakeCalDavServer();
        var settings = new FakeSettingsRepo
        {
            CalendarProvider = CalendarProviderKind.CalDav,
            CalDav = new CalDavSettings(FakeCalDavServer.Base + FakeCalDavServer.Collection, "a@example.org", "pw"),
        };
        var store = new FakeEventCategoryStore
        {
            Categories = [new EventCategory("Arbeit", 0), new EventCategory("Sport", 1)],
        };
        var provider = new CalDavCalendarProvider(settings, new Factory(server),
            Options.Create(new AuthOptions()), Options.Create(new NetworkOptions()), Berlin,
            NullLogger<CalDavCalendarProvider>.Instance, store);
        return (provider, server);
    }

    private static string Cal(string body) => "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" + body + "END:VCALENDAR\r\n";

    private static string Single(string extra = "") =>
        "BEGIN:VEVENT\r\nUID:e1\r\nDTSTART:20261217T120000Z\r\nDTEND:20261217T130000Z\r\nSUMMARY:Essen\r\n" + extra + "END:VEVENT\r\n";

    private const string Series =
        "BEGIN:VEVENT\r\nUID:s1\r\nDTSTART;TZID=Europe/Berlin:20261214T090000\r\nDTEND;TZID=Europe/Berlin:20261214T100000\r\n" +
        "RRULE:FREQ=DAILY;COUNT=3\r\nSUMMARY:Training\r\nCATEGORIES:Sport\r\nX-NAUASSIST-CATEGORY-SOURCE:ai\r\nEND:VEVENT\r\n" +
        "BEGIN:VEVENT\r\nUID:s1\r\nRECURRENCE-ID;TZID=Europe/Berlin:20261215T090000\r\nDTSTART;TZID=Europe/Berlin:20261215T140000\r\n" +
        "DTEND;TZID=Europe/Berlin:20261215T150000\r\nSUMMARY:Training spät\r\nEND:VEVENT\r\n";

    [Fact]
    public async Task Update_NutzerErsetztKiEinordnung_VermerkBleibt()
    {
        var (p, s) = Create();
        var href = s.Put("e1.ics", Cal(Single(
            "CATEGORIES:Sport\r\nPRIORITY:1\r\nX-NAUASSIST-CATEGORY-SOURCE:ai\r\nX-NAUASSIST-PRIORITY-SOURCE:ai\r\n")));

        await p.UpdateEventAsync(CalDavCalendarProvider.EncodeId(href, null), new EventUpdate(
            Category: "Arbeit", CategorySource: TagSource.User, IsImportant: false, ImportanceSource: TagSource.User),
            EventScope.Instance, CancellationToken.None);

        s.Ics(href).Should().Contain("X-NAUASSIST-CATEGORY-SOURCE:user");
        var ev = (await p.GetEventsAsync(From, To, CancellationToken.None)).Single();
        (ev.Category, ev.IsImportant, ev.ImportanceSource).Should().Be(("Arbeit", false, TagSource.User));
    }

    [Fact]
    public async Task Read_OhneKategorie_None()
    {
        var (p, s) = Create();
        s.Put("e1.ics", Cal(Single()));

        var ev = (await p.GetEventsAsync(From, To, CancellationToken.None)).Single();

        ev.Category.Should().BeNull();
        ev.CategorySource.Should().Be(TagSource.None);
        ev.IsImportant.Should().BeFalse();
        ev.ImportanceSource.Should().Be(TagSource.None);
    }

    [Fact]
    public async Task Read_FremdeKategorieOhneMarker_GiltAlsNutzer_NurListenkategorie()
    {
        var (p, s) = Create();
        s.Put("e1.ics", Cal(Single("CATEGORIES:Privat,arbeit\r\nPRIORITY:2\r\n")));

        var ev = (await p.GetEventsAsync(From, To, CancellationToken.None)).Single();

        ev.Category.Should().Be("Arbeit", "Schreibweise der Liste, fremde Kategorie übersprungen");
        ev.CategorySource.Should().Be(TagSource.User);
        ev.IsImportant.Should().BeTrue();
        ev.ImportanceSource.Should().Be(TagSource.User);
    }

    [Fact]
    public async Task Read_Ausnahme_ErbtVomMaster()
    {
        var (p, s) = Create();
        s.Put("s1.ics", Cal(Series));

        var events = await p.GetEventsAsync(From, To, CancellationToken.None);

        events.Should().HaveCount(3);
        events.Should().OnlyContain(e => e.Category == "Sport" && e.CategorySource == TagSource.Ai);
    }

    [Fact]
    public async Task Update_KiKategorie_BehältFremdeKategorie_SetztMarker()
    {
        var (p, s) = Create();
        var href = s.Put("e1.ics", Cal(Single("CATEGORIES:Privat\r\nLOCATION:Kantine\r\n")));

        await p.UpdateEventAsync(CalDavCalendarProvider.EncodeId(href, null),
            new EventUpdate(Category: "sport", CategorySource: TagSource.Ai, IsImportant: true, ImportanceSource: TagSource.Ai),
            EventScope.Series, CancellationToken.None);

        var ics = s.Ics(href)!;
        ics.Should().Contain("Sport").And.Contain("Privat").And.Contain("LOCATION:Kantine");
        ics.Should().Contain("X-NAUASSIST-CATEGORY-SOURCE:ai").And.Contain("PRIORITY:1").And.Contain("X-NAUASSIST-PRIORITY-SOURCE:ai");

        var ev = (await p.GetEventsAsync(From, To, CancellationToken.None)).Single();
        ev.Category.Should().Be("Sport");
        ev.CategorySource.Should().Be(TagSource.Ai);
        ev.IsImportant.Should().BeTrue();
        ev.ImportanceSource.Should().Be(TagSource.Ai);
    }

    [Fact]
    public async Task Update_KategorieLeeren_EntferntNurEigene()
    {
        var (p, s) = Create();
        var href = s.Put("e1.ics", Cal(Single("CATEGORIES:Arbeit,Privat\r\nX-NAUASSIST-CATEGORY-SOURCE:user\r\n")));

        await p.UpdateEventAsync(CalDavCalendarProvider.EncodeId(href, null), new EventUpdate(Category: ""),
            EventScope.Series, CancellationToken.None);

        var ics = s.Ics(href)!;
        ics.Should().Contain("Privat").And.NotContain("Arbeit").And.NotContain("X-NAUASSIST-CATEGORY-SOURCE");
    }

    [Fact]
    public async Task Update_UnbekannteKategorie_Wirft()
    {
        var (p, s) = Create();
        var href = s.Put("e1.ics", Cal(Single()));

        var act = () => p.UpdateEventAsync(CalDavCalendarProvider.EncodeId(href, null), new EventUpdate(Category: "Urlaub"),
            EventScope.Series, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Update_WichtigkeitAutomatisch_NimmtKiPrioritaetZurueck()
    {
        var (p, s) = Create();
        var href = s.Put("e1.ics", Cal(Single("PRIORITY:1\r\nX-NAUASSIST-PRIORITY-SOURCE:ai\r\n")));

        await p.UpdateEventAsync(CalDavCalendarProvider.EncodeId(href, null), new EventUpdate(ImportanceSource: TagSource.None),
            EventScope.Series, CancellationToken.None);

        var ev = (await p.GetEventsAsync(From, To, CancellationToken.None)).Single();
        ev.IsImportant.Should().BeFalse();
        ev.ImportanceSource.Should().Be(TagSource.None);
    }

    [Fact]
    public async Task Create_MitNutzerKategorie_SchreibtUserMarker()
    {
        var (p, s) = Create();

        var id = await p.CreateEventAsync(new NewEvent("Meeting", From.AddHours(9), From.AddHours(10), null, null,
            Category: "Arbeit"), CancellationToken.None);

        var ics = s.Ics(CalDavCalendarProvider.DecodeHref(id))!;
        ics.Should().Contain("CATEGORIES:Arbeit").And.Contain("X-NAUASSIST-CATEGORY-SOURCE:user").And.NotContain("PRIORITY");
    }

    [Fact]
    public async Task Update_InstanzEinerKategorisiertenSerie_AusnahmeBehältKategorie()
    {
        var (p, s) = Create();
        var href = s.Put("s1.ics", Cal(Series));

        await p.UpdateEventAsync(CalDavCalendarProvider.EncodeId(href, "20261216T080000Z"), new EventUpdate(Title: "Nur heute"),
            EventScope.Instance, CancellationToken.None);

        var events = await p.GetEventsAsync(From, To, CancellationToken.None);
        events.Single(e => e.Title == "Nur heute").Category.Should().Be("Sport");
    }
}
