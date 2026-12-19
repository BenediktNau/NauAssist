using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NauAssist.Backend.Features.Calendar;
using NauAssist.Backend.Features.Calendar.Categories;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Calendar.Categories;

public sealed class EventCategorizerTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-21T09:00:00+01:00");

    private sealed class Factory(ILlmClient client) : ILlmClientFactory
    {
        public Task<ILlmClient> CreateAsync(CancellationToken ct) => Task.FromResult(client);
    }

    private static (EventCategorizer Sut, FakeCalendarProvider Calendar, FakeLlmClient Llm, FakeSettingsRepo Settings) Create()
    {
        var calendar = new FakeCalendarProvider();
        var llm = new FakeLlmClient();
        var settings = new FakeSettingsRepo { CalendarProvider = CalendarProviderKind.CalDav, LlmConfigured = true };
        var store = new FakeEventCategoryStore
        {
            Categories = [new EventCategory("Arbeit", 0), new EventCategory("Sport", 1, "Training")],
        };
        var sut = new EventCategorizer(calendar, store, settings, new Factory(llm), Berlin, NullLogger<EventCategorizer>.Instance);
        return (sut, calendar, llm, settings);
    }

    private static CalendarEvent Ev(string id, string title, TagSource catSrc = TagSource.None, string? cat = null,
        TagSource impSrc = TagSource.None, bool imp = false, string? series = null) =>
        new(id, title, T0, T0.AddHours(1), null, null, SeriesId: series, Category: cat, CategorySource: catSrc,
            IsImportant: imp, ImportanceSource: impSrc);

    [Fact]
    public async Task Categorize_SchreibtKiErgebnis_UeberspringtNutzerwerte()
    {
        var (sut, cal, llm, _) = Create();
        cal.Seed(
            Ev("a", "Training"),
            Ev("b", "Zahnarzt", catSrc: TagSource.User, cat: "Arbeit", impSrc: TagSource.User),
            Ev("c", "Team-Meeting"));
        llm.QueueResponse(new TextDeltaChunk(
            """{"results":[{"n":1,"category":"sport","important":false},{"n":2,"category":"Arbeit","important":true}]}"""));

        var result = await sut.CategorizeAsync(T0.AddDays(-1), T0.AddDays(1), reevaluateAi: false, CancellationToken.None);

        result.Checked.Should().Be(2, "Termin b ist komplett vom Nutzer gesetzt");
        cal.Updates.Should().HaveCount(2);
        var a = cal.Updates.Single(u => u.EventId == "a");
        a.Update.Category.Should().Be("Sport");
        a.Update.CategorySource.Should().Be(TagSource.Ai);
        a.Update.IsImportant.Should().BeFalse();
        a.Update.ImportanceSource.Should().Be(TagSource.Ai);
        a.Scope.Should().Be(EventScope.Series);
        var c = cal.Updates.Single(u => u.EventId == "c");
        c.Update.Category.Should().Be("Arbeit");
        c.Update.IsImportant.Should().BeTrue();
    }

    [Fact]
    public async Task Categorize_SerieNurEinmal()
    {
        var (sut, cal, llm, _) = Create();
        cal.Seed(
            Ev("s#1", "Training", series: "s"),
            Ev("s#2", "Training", series: "s") with { Start = T0.AddDays(1), End = T0.AddDays(1).AddHours(1) });
        llm.QueueResponse(new TextDeltaChunk("""{"results":[{"n":1,"category":"Sport","important":false}]}"""));

        await sut.CategorizeAsync(T0.AddDays(-1), T0.AddDays(3), reevaluateAi: false, CancellationToken.None);

        cal.Updates.Should().ContainSingle();
    }

    [Fact]
    public async Task Categorize_UnbekannteKategorie_VermerktKeinTreffer()
    {
        var (sut, cal, llm, _) = Create();
        cal.Seed(Ev("a", "Geburtstag Oma"));
        llm.QueueResponse(new TextDeltaChunk("""{"results":[{"n":1,"category":"Familie","important":false}]}"""));

        await sut.CategorizeAsync(T0.AddDays(-1), T0.AddDays(1), reevaluateAi: false, CancellationToken.None);

        var u = cal.Updates.Single().Update;
        u.Category.Should().Be("");
        u.CategorySource.Should().Be(TagSource.Ai);
    }

    [Fact]
    public async Task Categorize_BereitsKiEingeordnet_OhneNeubewertungKeinAufruf()
    {
        var (sut, cal, llm, _) = Create();
        cal.Seed(Ev("a", "Training", catSrc: TagSource.Ai, cat: "Sport", impSrc: TagSource.Ai));

        var result = await sut.CategorizeAsync(T0.AddDays(-1), T0.AddDays(1), reevaluateAi: false, CancellationToken.None);

        result.Checked.Should().Be(0);
        llm.CapturedCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Categorize_Neubewertung_UnveraendertSchreibtNichts()
    {
        var (sut, cal, llm, _) = Create();
        cal.Seed(Ev("a", "Training", catSrc: TagSource.Ai, cat: "Sport", impSrc: TagSource.Ai));
        llm.QueueResponse(new TextDeltaChunk("""{"results":[{"n":1,"category":"Sport","important":false}]}"""));

        await sut.CategorizeAsync(T0.AddDays(-1), T0.AddDays(1), reevaluateAi: true, CancellationToken.None);

        cal.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Categorize_KeinCalDav_TutNichts()
    {
        var (sut, cal, llm, settings) = Create();
        settings.CalendarProvider = CalendarProviderKind.Google;
        cal.Seed(Ev("a", "Training"));

        var result = await sut.CategorizeAsync(T0.AddDays(-1), T0.AddDays(1), reevaluateAi: false, CancellationToken.None);

        result.Checked.Should().Be(0);
        llm.CapturedCalls.Should().BeEmpty();
    }

    [Fact]
    public void ParseDecisions_ToleriertTextUndUngueltigeNummern()
    {
        var raw = "Hier ist das Ergebnis:\n```json\n{\"results\":[{\"n\":\"1\",\"category\":\"null\",\"important\":true},{\"n\":9,\"category\":\"Sport\"}]}\n```";

        var d = EventCategorizer.ParseDecisions(raw, 2);

        d.Should().ContainSingle();
        d[1].Category.Should().BeNull();
        d[1].Important.Should().BeTrue();
    }

    [Fact]
    public void ParseDecisions_KaputtesJson_Leer()
    {
        EventCategorizer.ParseDecisions("{results: kaputt", 1).Should().BeEmpty();
    }

    [Fact]
    public async Task Suggest_LiefertBereinigteListe()
    {
        var (sut, cal, llm, _) = Create();
        cal.Seed(Ev("a", "Training"), Ev("b", "Meeting"));
        llm.QueueResponse(new TextDeltaChunk(
            """{"categories":[{"name":"Sport","hint":"Training"},{"name":"sport"},{"name":"Arbeit, Büro"},{"name":""}]}"""));

        var list = await sut.SuggestAsync(T0, CancellationToken.None);

        list.Select(c => c.Name).Should().Equal("Sport", "Arbeit Büro");
        list.Select(c => c.ColorIndex).Should().Equal(0, 1);
    }
}
