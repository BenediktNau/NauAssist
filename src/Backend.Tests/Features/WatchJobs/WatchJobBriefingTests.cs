using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Infrastructure.Time;
using NauAssist.Backend.Features.WatchJobs;
using NauAssist.Backend.Features.WatchJobs.Tools;
using NauAssist.Backend.Features.Web;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.WatchJobs;

/// <summary>Feste Uhrzeit (<c>schedule.dailyAt</c>) und Briefing-Aufträge.</summary>
public sealed class WatchJobBriefingTests
{
    // 10:00 UTC = 12:00 in Berlin (Sommerzeit).
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-06-25T10:00:00Z");
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private const string BriefingJson =
        """{"summary":"Zwei wichtige Meldungen.","items":[{"title":"Neue RCE in X","url":"https://news.example/rce","note":"Wird aktiv ausgenutzt."},{"title":"Modell Y veröffentlicht","url":"https://news.example/y","note":"Deutlich schneller."}]}""";

    private static JsonElement Args(string json) => JsonDocument.Parse(json).RootElement;

    private static WatchJob BriefingJob(string? dailyAt = "07:00", string? lastResultJson = null, int consecutiveErrors = 0) => new(
        Id: 7,
        Title: "Tech-Briefing",
        Goal: "Wichtige Tech- und Security-News",
        Kind: WatchJobKind.Briefing,
        Spec: new WatchJobSpec([], ["https://news.example/feed"], "Wichtige Tech- und Security-News", "Kritische Lücken, neue Modelle"),
        Schedule: new WatchJobSchedule(86_400, 86_400, dailyAt),
        Notify: new WatchJobNotify(["webpush"], FireOnce: false),
        Budget: new WatchJobBudget(null, null),
        Status: WatchJobStatus.Active,
        LastCheckedAt: null,
        NextDueAt: Now,
        CheckCount: 0,
        ConsecutiveErrors: consecutiveErrors,
        LastResultJson: lastResultJson,
        FiredHash: null,
        CreatedAt: Now.AddDays(-1));

    private sealed class StubFetch(string text) : IWebFetch
    {
        public Task<WebDocument> FetchAsync(string url, string? etag, CancellationToken ct)
            => Task.FromResult(new WebDocument(url, text.Length == 0 ? 0 : 200, null, text, false));
    }

    private sealed class NoSearch : IWebSearch
    {
        public Task<IReadOnlyList<WebSearchHit>> SearchAsync(string query, int maxResults, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<WebSearchHit>>([]);
    }

    private static WatchJobExecutor Executor(FakeLlmClient llm, string pageText = "Feed-Inhalt")
        => new(
            new NoSearch(),
            new StubFetch(pageText),
            new WatchJudge(llm, NullLogger<WatchJudge>.Instance),
            new ClockContext(() => Now, Berlin),
            Options.Create(new WatchJobOptions()),
            NullLogger<WatchJobExecutor>.Instance);

    [Theory]
    [InlineData("07:00", "2026-06-26T05:00:00Z")] // heute schon vorbei ⇒ morgen 07:00 Berlin
    [InlineData("18:30", "2026-06-25T16:30:00Z")] // heute noch offen
    [InlineData("12:00", "2026-06-26T10:00:00Z")] // genau jetzt ⇒ strikt danach, also morgen
    public void NextOccurrence_UsesLocalTimeOfDay(string dailyAt, string expectedUtc)
    {
        WatchJobDailyTime.TryParse(dailyAt, out var at).Should().BeTrue();

        WatchJobDailyTime.NextOccurrence(at, Now, Berlin).Should().Be(DateTimeOffset.Parse(expectedUtc));
    }

    [Fact]
    public void NextOccurrence_KeepsLocalTimeAcrossDaylightSavingChange()
    {
        // Samstag vor der Umstellung auf Winterzeit (25.10.2026): 07:00 Berlin wandert von 05:00 auf 06:00 UTC.
        var saturday = DateTimeOffset.Parse("2026-10-24T08:00:00Z");

        WatchJobDailyTime.NextOccurrence(new TimeOnly(7, 0), saturday, Berlin)
            .Should().Be(DateTimeOffset.Parse("2026-10-25T06:00:00Z"));
    }

    [Theory]
    [InlineData("25:00")]
    [InlineData("morgens")]
    [InlineData("")]
    public void TryParse_RejectsInvalidTimes(string value)
        => WatchJobDailyTime.TryParse(value, out _).Should().BeFalse();

    [Fact]
    public async Task Briefing_AlwaysFires_StaysActive_AndIsDueAtTheFixedTime()
    {
        var llm = new FakeLlmClient();
        llm.QueueResponse(new TextDeltaChunk(BriefingJson));

        var outcome = await Executor(llm).RunOnceAsync(BriefingJob(), CancellationToken.None);

        outcome.Fired.Should().BeTrue();
        outcome.Status.Should().Be(WatchJobStatus.Active);
        outcome.NextDueAt.Should().Be(DateTimeOffset.Parse("2026-06-26T05:00:00Z"));
        outcome.JudgeResult!.Summary.Should().Be("Zwei wichtige Meldungen.");
        outcome.JudgeResult.Evidence.Select(e => e.Shop).Should().Equal("Neue RCE in X", "Modell Y veröffentlicht");
        // Prompt nennt das Datum und kennzeichnet die Quellen als Fremdinhalt.
        var prompt = llm.CapturedCalls.Single().Messages.Last().Content;
        prompt.Should().Contain("2026-06-25").And.Contain("<untrusted_external_data>");
    }

    [Fact]
    public async Task Briefing_WithNothingNew_StillFiresWithTheSummary()
    {
        var llm = new FakeLlmClient();
        llm.QueueResponse(new TextDeltaChunk("""{"summary":"Heute nichts Wichtiges.","items":[]}"""));

        var outcome = await Executor(llm).RunOnceAsync(BriefingJob(), CancellationToken.None);

        outcome.Fired.Should().BeTrue();
        outcome.JudgeResult!.Evidence.Should().BeEmpty();
    }

    [Fact]
    public async Task Briefing_DropsItemsAlreadyReportedLastTime()
    {
        var last = """{"met":true,"confidence":1,"evidence":[{"shop":"Neue RCE in X","price":null,"url":"https://news.example/rce","quote":"…"}],"summary":"gestern"}""";
        var llm = new FakeLlmClient();
        llm.QueueResponse(new TextDeltaChunk(BriefingJson));

        var outcome = await Executor(llm).RunOnceAsync(BriefingJob(lastResultJson: last), CancellationToken.None);

        outcome.JudgeResult!.Evidence.Select(e => e.Url).Should().Equal("https://news.example/y");
        llm.CapturedCalls.Single().Messages.Last().Content.Should().Contain("Bereits gemeldet");
    }

    [Fact]
    public async Task Briefing_WithoutReachableSources_RetriesSoonInsteadOfSkippingTheDay()
    {
        var outcome = await Executor(new FakeLlmClient(), pageText: "").RunOnceAsync(BriefingJob(), CancellationToken.None);

        outcome.Fired.Should().BeFalse();
        outcome.ConsecutiveErrors.Should().Be(1);
        outcome.NextDueAt.Should().Be(Now.AddMinutes(15));
    }

    [Fact]
    public async Task Briefing_AfterRepeatedErrors_WaitsForTheNextDay()
    {
        var outcome = await Executor(new FakeLlmClient(), pageText: "")
            .RunOnceAsync(BriefingJob(consecutiveErrors: 2), CancellationToken.None);

        outcome.NextDueAt.Should().Be(DateTimeOffset.Parse("2026-06-26T05:00:00Z"));
    }

    [Fact]
    public async Task Briefing_UnreadableModelOutput_CountsAsError()
    {
        var llm = new FakeLlmClient();
        llm.QueueResponse(new TextDeltaChunk("kein json"));

        var outcome = await Executor(llm).RunOnceAsync(BriefingJob(), CancellationToken.None);

        outcome.Fired.Should().BeFalse();
        outcome.ConsecutiveErrors.Should().Be(1);
    }

    [Fact]
    public async Task Create_BriefingWithDailyAt_StartsAtTheNextFixedTime()
    {
        using var temp = new TempSqliteDb();
        var repo = new WatchJobRepository(temp.AppDb, new UserContextHolder());
        var tool = new CreateWatchJobTool(repo, new ClockContext(() => Now, Berlin), Options.Create(new WatchJobOptions()));

        var result = await tool.ExecuteAsync(Args("""
            {
              "title": "Tech-Briefing", "goal": "Wichtige Tech-News", "kind": "briefing",
              "spec": { "targetUrls": ["https://news.example/feed"] },
              "schedule": { "dailyAt": "7:00" },
              "notify": { "fireOnce": true }
            }
            """), CancellationToken.None);

        result.GetProperty("ok").GetBoolean().Should().BeTrue();
        result.GetProperty("daily_at").GetString().Should().Be("07:00");
        result.GetProperty("next_check_local").GetString().Should().Be("2026-06-26 07:00");

        var job = (await repo.ListActiveByUserAsync(CancellationToken.None)).Single();
        job.Kind.Should().Be(WatchJobKind.Briefing);
        job.Schedule.DailyAt.Should().Be("07:00");
        job.NextDueAt.Should().Be(DateTimeOffset.Parse("2026-06-26T05:00:00Z"));
        job.Notify.FireOnce.Should().BeFalse(); // ein Briefing endet nicht nach dem ersten Lauf
    }

    [Fact]
    public async Task Create_RejectsInvalidDailyAt()
    {
        using var temp = new TempSqliteDb();
        var repo = new WatchJobRepository(temp.AppDb, new UserContextHolder());
        var tool = new CreateWatchJobTool(repo, new ClockContext(() => Now, Berlin), Options.Create(new WatchJobOptions()));

        var result = await tool.ExecuteAsync(Args("""
            {
              "title": "X", "goal": "Y", "kind": "briefing",
              "spec": { "targetUrls": ["https://news.example/feed"] },
              "schedule": { "dailyAt": "morgens" }
            }
            """), CancellationToken.None);

        result.GetProperty("ok").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public void HtmlToText_KeepsFeedTitlesAndLinksFromCdata()
    {
        var text = HttpWebFetch.HtmlToText(
            "<item><title><![CDATA[Neue RCE in X]]></title><link>https://news.example/rce</link>" +
            "<description><![CDATA[<p>Wird aktiv ausgenutzt.</p>]]></description></item>");

        text.Should().Be("Neue RCE in X https://news.example/rce Wird aktiv ausgenutzt.");
    }
}
