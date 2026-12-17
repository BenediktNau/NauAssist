using System.Reflection;
using Dapper;
using Microsoft.Extensions.Logging;

namespace NauAssist.Backend.Features.Infrastructure.Persistence;

public sealed class DbInitializer
{
    private readonly AppDb _db;
    private readonly ILogger<DbInitializer> _logger;

    public DbInitializer(AppDb db, ILogger<DbInitializer> logger)
    {
        _db = db;
        _logger = logger;
    }

    public void Initialize()
    {
        using var conn = _db.OpenConnection();

        // schema_version-Tabelle ist Teil von Migration 0001 — Sonderbehandlung beim ersten Lauf:
        // existiert die Tabelle nicht, ist es ein Fresh-DB-Lauf, alle Migrationen sind ungelaufen.
        var hasSchemaTable = conn.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='schema_version';") == 1;

        var appliedVersions = hasSchemaTable
            ? conn.Query<string>("SELECT version FROM schema_version;").ToHashSet()
            : new HashSet<string>();

        RepairMigration0017Collision(conn, appliedVersions);

        var migrations = LoadMigrations();

        foreach (var (version, sql) in migrations.OrderBy(m => m.Version))
        {
            if (appliedVersions.Contains(version))
            {
                _logger.LogDebug("Migration {Version} bereits angewendet, überspringe.", version);
                continue;
            }

            _logger.LogInformation("Wende Migration {Version} an.", version);

            using var tx = conn.BeginTransaction();
            try
            {
                conn.Execute(sql, transaction: tx);

                conn.Execute(
                    "INSERT INTO schema_version(version, applied_at) VALUES(@v, @a);",
                    new { v = version, a = DateTimeOffset.UtcNow.ToString("O") },
                    transaction: tx);

                tx.Commit();
            }
            catch
            {
                tx.Rollback();
                throw;
            }
        }

        HardenPermissions();
    }

    /// <summary>
    /// Kurzzeitig gab es zwei Migrationen mit der Nummer 0017 (mail + security_hardening). Eine DB,
    /// die in diesem Stand gestartet wurde, hat unter "0017" die Mail-Migration verbucht und ist dann
    /// abgebrochen — die Security-Migration fehlt. Erkennbar daran, dass rules.user_id nicht existiert.
    /// Dann den Eintrag zurücknehmen: 0017_security_hardening läuft nach, 0018_mail ist idempotent.
    /// </summary>
    private void RepairMigration0017Collision(System.Data.IDbConnection conn, HashSet<string> appliedVersions)
    {
        if (!appliedVersions.Contains("0017")) return;

        var hasRulesUserId = conn.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM pragma_table_info('rules') WHERE name = 'user_id';") > 0;
        if (hasRulesUserId) return;

        _logger.LogWarning(
            "schema_version enthält 0017, aber rules.user_id fehlt (Nummernkollision zweier Migrationen). Hole 0017_security_hardening nach.");
        conn.Execute("DELETE FROM schema_version WHERE version = '0017';");
        appliedVersions.Remove("0017");
    }

    private void HardenPermissions()
    {
        if (!OperatingSystem.IsLinux()) return;
        if (!File.Exists(_db.DatabasePath)) return;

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

    private static IReadOnlyList<(string Version, string Sql)> LoadMigrations()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var prefix = "NauAssist.Backend.Features.Infrastructure.Persistence.Migrations.";

        var result = new List<(string, string)>();
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(prefix) || !name.EndsWith(".sql"))
            {
                continue;
            }

            var relative = name[prefix.Length..^4]; // "0001_Init"
            var version = relative.Split('_', 2)[0]; // "0001"

            using var stream = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"Migration-Resource {name} nicht lesbar.");
            using var reader = new StreamReader(stream);
            var sql = reader.ReadToEnd();

            result.Add((version, sql));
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
