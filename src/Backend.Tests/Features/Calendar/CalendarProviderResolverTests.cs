using AwesomeAssertions;
using NauAssist.Backend.Features.Calendar;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Calendar;

public sealed class CalendarProviderResolverTests
{
    private sealed class Named(string name) : ICalendarProvider
    {
        public Task<IReadOnlyList<CalendarEvent>> GetEventsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<CalendarEvent>>([new CalendarEvent(name, name, from, to, null, null)]);
        public Task<string> CreateEventAsync(NewEvent ev, CancellationToken ct) => Task.FromResult(name);
        public Task DeleteEventAsync(string eventId, EventScope scope, CancellationToken ct) => Task.CompletedTask;
        public Task UpdateEventAsync(string eventId, EventUpdate update, EventScope scope, CancellationToken ct) => Task.CompletedTask;
    }

    private static CalendarProviderResolver Resolver(FakeSettingsRepo settings) =>
        new(settings, () => new Named("google"), () => new Named("caldav"));

    [Fact]
    public async Task Google_Default()
    {
        var id = await Resolver(new FakeSettingsRepo()).CreateEventAsync(null!, CancellationToken.None);

        id.Should().Be("google");
    }

    [Fact]
    public async Task CalDav_WennGesetzt()
    {
        var settings = new FakeSettingsRepo { CalendarProvider = CalendarProviderKind.CalDav };

        var events = await Resolver(settings).GetEventsAsync(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, CancellationToken.None);

        events.Single().Id.Should().Be("caldav");
    }
}
