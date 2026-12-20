using AwesomeAssertions;
using NauAssist.Backend.Features.AutonomousAgent;
using NauAssist.Backend.Features.AutonomousAgent.Classification;

namespace NauAssist.Backend.Tests.Features.AutonomousAgent;

public sealed class EventConfirmationTests
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    [Fact]
    public void ParseEventTime_LocalTimeWithoutOffset_IsInterpretedInUserZone()
    {
        var parsed = AutonomousReasoner.ParseEventTime("2026-12-22T19:45", Berlin);

        parsed.Should().Be(new DateTimeOffset(2026, 12, 22, 19, 45, 0, TimeSpan.FromHours(1)));
    }

    [Fact]
    public void ParseEventTime_SummerTime_UsesDaylightOffset()
    {
        var parsed = AutonomousReasoner.ParseEventTime("2026-07-01T12:00", Berlin);

        parsed.Should().Be(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.FromHours(2)));
    }

    [Fact]
    public void ParseEventTime_KeepsExplicitOffset()
    {
        var parsed = AutonomousReasoner.ParseEventTime("2026-12-22T18:45:00Z", Berlin);

        parsed.Should().Be(new DateTimeOffset(2026, 12, 22, 18, 45, 0, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2026-12-22")] // ohne Uhrzeit kein fester Termin
    [InlineData("irgendwann")]
    public void ParseEventTime_ReturnsNull_WithoutUsableTime(string? value)
    {
        AutonomousReasoner.ParseEventTime(value, Berlin).Should().BeNull();
    }

    [Fact]
    public void CheapPreFilter_LetsReservationConfirmationThrough()
    {
        CheapPreFilter.LooksLikeSchedulingIntent("Ihre Reservierung wurde bestätigt").Should().BeTrue();
    }
}
