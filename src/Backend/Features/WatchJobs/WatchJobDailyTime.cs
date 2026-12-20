using System.Globalization;

namespace NauAssist.Backend.Features.WatchJobs;

/// <summary>
/// Feste Tageszeit eines Watch-Jobs (<c>schedule.dailyAt</c>, Format <c>HH:mm</c> in der
/// Zeitzone des Nutzers). Jobs mit fester Zeit laufen genau einmal täglich — ohne Backoff,
/// Jitter oder Hot-Mode.
/// </summary>
public static class WatchJobDailyTime
{
    private static readonly string[] Formats = ["HH:mm", "H:mm"];

    public static bool TryParse(string? value, out TimeOnly time)
        => TimeOnly.TryParseExact(value?.Trim(), Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    /// <summary>Der nächste Zeitpunkt strikt nach <paramref name="now"/>, an dem es lokal <paramref name="at"/> ist.</summary>
    public static DateTimeOffset NextOccurrence(TimeOnly at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        for (var day = 0; day < 3; day++)
        {
            var local = today.AddDays(day).ToDateTime(at);
            // Zeitumstellung: die Uhrzeit existiert an diesem Tag nicht ⇒ eine Stunde später.
            if (zone.IsInvalidTime(local)) local = local.AddHours(1);

            var candidate = new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
            if (candidate > now) return candidate;
        }

        return now.AddDays(1);
    }
}
