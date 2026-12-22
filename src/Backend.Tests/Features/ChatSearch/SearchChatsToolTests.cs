using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NauAssist.Backend.Features.ChatSearch;

namespace NauAssist.Backend.Tests.Features.ChatSearch;

public sealed class SearchChatsToolTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static Task<JsonElement> Call(object args, params IChatSearchSource[] sources) =>
        new SearchChatsTool(sources, Berlin, NullLogger<SearchChatsTool>.Instance)
            .ExecuteAsync(JsonSerializer.SerializeToElement(args), CancellationToken.None);

    private static ChatSearchHit Hit(string source, string text, int hourUtc, bool fromMe = false) =>
        new(source, "Praxis", "Anna", fromMe, text, new DateTimeOffset(2026, 12, 22, hourUtc, 0, 0, TimeSpan.Zero));

    private static FakeSource Source(string name, params ChatSearchHit[] hits) =>
        new(name, _ => new ChatSearchResult(hits, false, ["Praxis"], hits.LastOrDefault()?.SentAt));

    [Fact]
    public async Task MergesAllSources_NewestFirst_InLocalTime()
    {
        var result = await Call(new { terms = new[] { "termin" } },
            Source("whatsapp", Hit("whatsapp", "18:30 passt", 9), Hit("whatsapp", "Termin?", 7)),
            Source("discord", Hit("discord", "ok", 8, fromMe: true)));

        result.GetProperty("ok").GetBoolean().Should().BeTrue();
        var messages = result.GetProperty("messages").EnumerateArray().ToList();
        messages.Select(m => m.GetProperty("untrusted_text").GetString()).Should().Equal("18:30 passt", "ok", "Termin?");
        messages[0].GetProperty("sent_at").GetString().Should().Be("2026-12-22T10:00:00+01:00");
        messages[1].GetProperty("sender").GetString().Should().Be("User selbst");
        result.GetProperty("more_available").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task ParsesDatesAsLocalTime_ToDayInclusive()
    {
        var source = Source("whatsapp");
        await Call(new { from = "2026-12-21", to = "2026-12-22" }, source);
        source.Last!.From.Should().Be(new DateTimeOffset(2026, 12, 20, 23, 0, 0, TimeSpan.Zero));
        source.Last.To.Should().Be(new DateTimeOffset(2026, 12, 22, 23, 0, 0, TimeSpan.Zero));

        await Call(new { from = "2026-12-21T08:00", to = "2026-12-21T09:00Z" }, source);
        source.Last.From.Should().Be(new DateTimeOffset(2026, 12, 21, 7, 0, 0, TimeSpan.Zero));
        source.Last.To.Should().Be(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task InvalidDates_ReturnError()
    {
        (await Call(new { from = "gestern" }, Source("whatsapp"))).GetProperty("ok").GetBoolean().Should().BeFalse();
        (await Call(new { from = "2026-12-22", to = "2026-12-20" }, Source("whatsapp"))).GetProperty("ok").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task AcceptsSingleStringAsTerm_AndCapsLimit()
    {
        var source = Source("whatsapp");
        await Call(new { terms = " arzt ", limit = 999 }, source);
        source.Last!.Terms.Should().Equal("arzt");
        source.Last.Limit.Should().Be(50);
    }

    [Fact]
    public async Task OneSourceDown_OthersStillAnswer()
    {
        var result = await Call(new { }, Down("discord"), Source("whatsapp", Hit("whatsapp", "hi", 9)));

        result.GetProperty("messages").GetArrayLength().Should().Be(1);
        result.GetProperty("unavailable_sources").EnumerateArray().Select(e => e.GetString()).Should().Equal("discord");
    }

    [Fact]
    public async Task AllSourcesDown_IsAnError_NotAnEmptyResult()
    {
        var result = await Call(new { }, Down("whatsapp"));

        result.GetProperty("ok").GetBoolean().Should().BeFalse();
        result.GetProperty("error").GetString().Should().Contain("nicht erreichbar");
    }

    [Fact]
    public async Task UnknownChat_NamesTheAvailableOnes()
    {
        var source = new FakeSource("whatsapp",
            q => new ChatSearchResult([], false, q.Chat is null ? ["Familie", "Praxis"] : [], null));

        var result = await Call(new { chat = "Zahnarzt" }, source);

        result.GetProperty("error").GetString().Should().Contain("Zahnarzt").And.Contain("Familie, Praxis");
    }

    [Fact]
    public async Task UnknownChat_WhenTheProbeFails_DoesNotClaimNothingIsReleased()
    {
        var source = new FakeSource("whatsapp",
            q => q.Chat is null ? throw new HttpRequestException("down") : new ChatSearchResult([], false, [], null));

        var error = (await Call(new { chat = "Praxis" }, source)).GetProperty("error").GetString();

        error.Should().Contain("Nicht erreichbar: whatsapp").And.NotContain("Einstellungen");
    }

    [Fact]
    public async Task NoReleasedChats_PointsToSettings()
    {
        var result = await Call(new { }, new FakeSource("whatsapp", _ => new ChatSearchResult([], false, [], null)));

        result.GetProperty("error").GetString().Should().Contain("freigegeben");
    }

    private static FakeSource Down(string name) => new(name, _ => throw new HttpRequestException("down"));

    private sealed class FakeSource(string name, Func<ChatSearchQuery, ChatSearchResult> search) : IChatSearchSource
    {
        public string Source => name;
        public ChatSearchQuery? Last { get; private set; }

        public Task<ChatSearchResult> SearchAsync(ChatSearchQuery query, CancellationToken ct)
        {
            Last = query;
            return Task.FromResult(search(query));
        }
    }
}
