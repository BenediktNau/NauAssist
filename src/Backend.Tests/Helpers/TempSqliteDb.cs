using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Infrastructure.Persistence;
using Npgsql;

namespace NauAssist.Backend.Tests.Helpers;

/// <summary>
/// Erzeugt eine frische Wegwerf-Datenbank, wendet alle Migrationen an und räumt am Ende auf.
/// Standard ist eine SQLite-Datei im temporären Verzeichnis. Ist die Umgebungsvariable
/// <c>NAUASSIST_TEST_POSTGRES</c> gesetzt (Connection-String eines Postgres-Users, der Datenbanken
/// anlegen darf), läuft dieselbe Test-Suite stattdessen gegen PostgreSQL — eine Datenbank pro Test.
/// (Der Klassenname ist historisch.)
/// </summary>
public sealed class TempSqliteDb : IDisposable
{
    private readonly string? _postgresDatabase;

    /// <summary>Pfad der SQLite-Datei (nur im SQLite-Modus sinnvoll).</summary>
    public string Path { get; }
    public AppDb AppDb { get; }

    /// <param name="initialize">false: nur die leere Datenbank anlegen (z.B. um einen Altbestand nachzustellen).</param>
    /// <param name="sqliteOnly">true: immer SQLite, auch im Postgres-Lauf (für SQLite-spezifische Tests).</param>
    public TempSqliteDb(bool initialize = true, bool sqliteOnly = false)
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"nauassist-test-{Guid.NewGuid():N}.db");

        var postgres = sqliteOnly ? null : TestPostgres.CreateDatabase();
        _postgresDatabase = postgres?.Database;
        var options = postgres is null
            ? new PersistenceOptions { DatabasePath = Path }
            : new PersistenceOptions { Provider = "postgres", ConnectionString = postgres.Value.ConnectionString };
        AppDb = new AppDb(Options.Create(options));

        if (initialize) Initialize();
    }

    public void Initialize() => new DbInitializer(AppDb, NullLogger<DbInitializer>.Instance).Initialize();

    public void Dispose()
    {
        try
        {
            if (_postgresDatabase is not null)
            {
                TestPostgres.DropDatabase(_postgresDatabase);
                return;
            }

            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(Path))
            {
                File.Delete(Path);
            }
        }
        catch
        {
            // OS-Aufräumung übernimmt im Notfall
        }
    }
}

/// <summary>Legt Wegwerf-Datenbanken auf dem per <c>NAUASSIST_TEST_POSTGRES</c> benannten Server an.</summary>
public static class TestPostgres
{
    private static readonly string? AdminConnectionString =
        Environment.GetEnvironmentVariable("NAUASSIST_TEST_POSTGRES");

    public static bool Enabled => !string.IsNullOrWhiteSpace(AdminConnectionString);

    public static (string Database, string ConnectionString)? CreateDatabase()
    {
        if (!Enabled) return null;

        var name = $"nauassist_test_{Guid.NewGuid():N}";
        Execute($"CREATE DATABASE \"{name}\";");
        // Pooling aus: sonst hält jeder Test Verbindungen offen und der Server läuft voll.
        var builder = new NpgsqlConnectionStringBuilder(AdminConnectionString) { Database = name, Pooling = false };
        return (name, builder.ConnectionString);
    }

    public static void DropDatabase(string name) => Execute($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE);");

    private static void Execute(string sql)
    {
        using var conn = new NpgsqlConnection(
            new NpgsqlConnectionStringBuilder(AdminConnectionString) { Pooling = false }.ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
