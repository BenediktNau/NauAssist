using System.Data.Common;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;

namespace NauAssist.Backend.Features.Infrastructure.Persistence;

/// <summary>
/// Bringt die Datenbank beim Start auf den aktuellen Stand — über EF-Core-Migrationen.
///
/// Übergang für bestehende SQLite-Installationen: Vor dem Umstieg auf EF Core wurde das Schema
/// von handgeschriebenen SQL-Migrationen verwaltet (Tabelle <c>schema_version</c>). Findet der
/// Initializer diese Tabelle, spielt er zuerst die noch fehlenden SQL-Migrationen ein und trägt
/// dann die erste EF-Migration als bereits angewendet ein, ohne sie auszuführen — die Daten
/// bleiben unangetastet. Frische Datenbanken (SQLite wie PostgreSQL) entstehen direkt aus den
/// EF-Migrationen.
/// </summary>
public sealed class DbInitializer
{
    private const string LegacyPrefix = "NauAssist.Backend.Features.Infrastructure.Persistence.Migrations.";

    private readonly AppDb _db;
    private readonly ILogger<DbInitializer> _logger;

    public DbInitializer(AppDb db, ILogger<DbInitializer> logger)
    {
        _db = db;
        _logger = logger;
    }

    public void Initialize()
    {
        using var db = _db.CreateContext();

        if (_db.Provider == DbProvider.Sqlite)
        {
            AdoptLegacySqliteSchema(db);
        }

        db.Database.Migrate();

        if (_db.Provider == DbProvider.Sqlite)
        {
            EnableWriteAheadLog(db);
        }

        HardenPermissions();
    }

    private void AdoptLegacySqliteSchema(NauAssistDbContext db)
    {
        var conn = db.Database.GetDbConnection();
        db.Database.OpenConnection();
        try
        {
            if (!TableExists(conn, "schema_version")) return; // frische oder reine EF-Datenbank

            var applied = Query(conn, "SELECT version FROM schema_version;").ToHashSet();
            RepairMigration0017Collision(conn, applied);
            foreach (var (version, sql) in LoadLegacyMigrations().OrderBy(m => m.Version))
            {
                if (applied.Contains(version)) continue;

                _logger.LogInformation("Wende SQL-Migration {Version} an (Altbestand).", version);
                using var tx = conn.BeginTransaction();
                Execute(conn, tx, sql);
                Execute(conn, tx, "INSERT INTO schema_version(version, applied_at) VALUES($v, $a);",
                    ("$v", version), ("$a", DateTimeOffset.UtcNow.ToString("O")));
                tx.Commit();
            }

            if (db.Database.GetAppliedMigrations().Any()) return; // Baseline bereits eingetragen

            var baseline = db.Database.GetMigrations().First();
            var history = db.GetService<IHistoryRepository>();
            _logger.LogInformation(
                "Bestehende Datenbank übernommen — EF-Migration {Migration} als angewendet eingetragen.", baseline);
            Execute(conn, null, history.GetCreateIfNotExistsScript());
            Execute(conn, null, history.GetInsertScript(new HistoryRow(baseline, ProductInfo.GetVersion())));
        }
        finally
        {
            db.Database.CloseConnection();
        }
    }

    /// <summary>
    /// Kurzzeitig gab es zwei Migrationen mit der Nummer 0017 (mail + security_hardening). Eine DB,
    /// die in diesem Stand gestartet wurde, hat unter "0017" die Mail-Migration verbucht und ist dann
    /// abgebrochen — die Security-Migration fehlt. Erkennbar daran, dass rules.user_id nicht existiert.
    /// Dann den Eintrag zurücknehmen: 0017_security_hardening läuft nach, 0018_mail ist idempotent.
    /// </summary>
    private void RepairMigration0017Collision(DbConnection conn, HashSet<string> applied)
    {
        if (!applied.Contains("0017")) return;

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('rules') WHERE name = 'user_id';";
            if (Convert.ToInt64(cmd.ExecuteScalar()) > 0) return;
        }

        _logger.LogWarning(
            "schema_version enthält 0017, aber rules.user_id fehlt (Nummernkollision zweier Migrationen). Hole 0017_security_hardening nach.");
        Execute(conn, null, "DELETE FROM schema_version WHERE version = '0017';");
        applied.Remove("0017");
    }

    private static bool TableExists(DbConnection conn, string name)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        AddParameter(cmd, "$name", name);
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }

    private static List<string> Query(DbConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        var result = new List<string>();
        while (reader.Read()) result.Add(reader.GetString(0));
        return result;
    }

    private static void Execute(
        DbConnection conn, DbTransaction? tx, string sql, params (string Name, string Value)[] parameters)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters) AddParameter(cmd, name, value);
        cmd.ExecuteNonQuery();
    }

    private static void AddParameter(DbCommand cmd, string name, string value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        cmd.Parameters.Add(p);
    }

    /// <summary>
    /// WAL-Modus (bleibt in der Datei gespeichert). Im Standard-Journal blockiert jeder Leser das
    /// Commit eines Schreibers; bei <c>INSERT … RETURNING</c> hat EF die neue ID dann schon gelesen,
    /// das Commit scheitert mit SQLITE_BUSY und der Fehler geht verloren – die Zeile ist still weg.
    /// Mit WAL blockieren Leser keine Schreiber mehr.
    /// </summary>
    private void EnableWriteAheadLog(NauAssistDbContext db)
    {
        var conn = db.Database.GetDbConnection();
        db.Database.OpenConnection();
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=WAL;";
            var mode = cmd.ExecuteScalar() as string;
            if (!string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("SQLite-WAL-Modus nicht aktiv (journal_mode={Mode}).", mode);
            }
        }
        finally
        {
            db.Database.CloseConnection();
        }
    }

    private void HardenPermissions()
    {
        if (!OperatingSystem.IsLinux()) return;
        if (_db.DatabasePath is null || !File.Exists(_db.DatabasePath)) return;

        try
        {
            File.SetUnixFileMode(
                _db.DatabasePath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "DB-Permission-Härtung auf 0600 fehlgeschlagen.");
        }
    }

    internal static IReadOnlyList<(string Version, string Sql)> LoadLegacyMigrations()
    {
        var assembly = Assembly.GetExecutingAssembly();

        var result = new List<(string, string)>();
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(LegacyPrefix) || !name.EndsWith(".sql"))
            {
                continue;
            }

            var relative = name[LegacyPrefix.Length..^4]; // "0001_Init"
            var version = relative.Split('_', 2)[0]; // "0001"

            using var stream = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"Migration-Resource {name} nicht lesbar.");
            using var reader = new StreamReader(stream);
            result.Add((version, reader.ReadToEnd()));
        }

        // Zwei Migrationen mit derselben Nummer (z.B. aus parallel gemergten Branches) würden
        // erst zur Laufzeit am UNIQUE-Constraint von schema_version scheitern — oder, schlimmer,
        // auf Bestands-DBs würde die zweite still übersprungen. Deshalb früh und deutlich abbrechen.
        var duplicates = result.GroupBy(m => m.Item1).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicates.Count > 0)
        {
            throw new InvalidOperationException(
                $"Migrationsnummer mehrfach vergeben: {string.Join(", ", duplicates)}. Jede Migration braucht eine eindeutige Nummer.");
        }

        return result;
    }
}
