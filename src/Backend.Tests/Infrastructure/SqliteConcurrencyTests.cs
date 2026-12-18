using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.WatchJobs;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Infrastructure;

/// <summary>
/// Ein gleichzeitiger Leser (z.B. der Scheduler-Tick) darf einen Schreibvorgang nie still
/// verschlucken: Entweder die Zeile ist danach da, oder der Schreiber bekommt eine Exception.
/// </summary>
public sealed class SqliteConcurrencyTests
{
    [Fact]
    public async Task Insert_WaehrendEinLeserAktivIst_GehtNichtVerloren()
    {
        using var temp = new TempSqliteDb(sqliteOnly: true);
        var repo = new WatchJobRepository(temp.AppDb, new UserContextHolder());

        // Leser mit offener Lesetransaktion (hält die Lesesperre wie ein laufender Scheduler-Tick).
        using var reader = new SqliteConnection($"Data Source={temp.Path};Pooling=False");
        reader.Open();
        using (var begin = reader.CreateCommand()) { begin.CommandText = "BEGIN; SELECT count(*) FROM watch_jobs;"; begin.ExecuteScalar(); }

        var insert = Task.Run(() => repo.InsertAsync(
            title: "t", goal: "g", kind: WatchJobKind.WebAvailability,
            spec: new WatchJobSpec(new[] { "q" }, Array.Empty<string>(), "frage?", "kriterium"),
            schedule: new WatchJobSchedule(60, 1800),
            notify: new WatchJobNotify(new[] { "webpush" }, FireOnce: true),
            budget: new WatchJobBudget(null, null),
            nextDueAt: DateTimeOffset.UtcNow.AddHours(1),
            now: DateTimeOffset.UtcNow,
            CancellationToken.None));

        await Task.Delay(300);
        using (var commit = reader.CreateCommand()) { commit.CommandText = "COMMIT;"; commit.ExecuteNonQuery(); }

        var job = await insert;

        using var check = new SqliteConnection($"Data Source={temp.Path};Pooling=False");
        check.Open();
        using var cmd = check.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM watch_jobs WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", job.Id);
        ((long)cmd.ExecuteScalar()!).Should().Be(1, "eine vergebene ID muss zu einer gespeicherten Zeile gehören");
    }
}
