using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.AutonomousAgent.Push;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.Chat;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;
using NauAssist.Backend.Features.Rules;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Infrastructure;

public sealed class DbInitializerTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    [Fact]
    public async Task Initialize_OnFreshDb_CreatesSchemaFromEfMigrations()
    {
        using var db = new TempSqliteDb(sqliteOnly: true);
        await using var ctx = db.AppDb.CreateContext();

        (await ctx.Database.GetAppliedMigrationsAsync()).Should().Equal(ctx.Database.GetMigrations())
            .And.Subject.First().Should().EndWith("_Baseline");
        (await ctx.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        Tables(db).Should().Contain(["rules", "messages", "audit_log", "mail_messages"])
            .And.NotContain("schema_version", "frische Datenbanken kennen die alte Versionstabelle nicht");
    }

    [Fact]
    public async Task Initialize_OnFreshDb_SeedsDefaultSettingsAndDefaultUser()
    {
        using var db = new TempSqliteDb();
        await using var ctx = db.AppDb.CreateContext();

        var settings = await ctx.AppSettings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value);
        settings.Should().Contain("llm.ollama.model", "gemma4:26b");
        settings.Should().NotContainKeys("llm.provider", "llm.gemini.model", "llm.gemini.api_key");
        (await ctx.Users.AsNoTracking().SingleAsync()).Id.Should().Be(DefaultUser.Id);
    }

    [Fact]
    public void Initialize_IsIdempotent()
    {
        using var db = new TempSqliteDb();

        db.Initialize();
        db.Initialize();

        using var ctx = db.AppDb.CreateContext();
        ctx.Database.GetAppliedMigrations().Should().Equal(ctx.Database.GetMigrations());
        ctx.AppSettings.Count(s => s.Key == "llm.ollama.model").Should().Be(1);
    }

    [Fact]
    public void Initialize_OnLinux_SetsDbPermissionsToOwnerOnly()
    {
        if (!OperatingSystem.IsLinux()) return; // Test ist Linux-spezifisch

        using var db = new TempSqliteDb(sqliteOnly: true);

        var mode = File.GetUnixFileMode(db.Path);
        var ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        mode.Should().Be(ownerOnly);
    }

    // --- Übernahme bestehender Installationen (Schema aus den alten SQL-Migrationen) ---

    [Fact]
    public async Task Initialize_MarksExistingMirroredMailsAsRuleChecked()
    {
        using var db = new TempSqliteDb(initialize: false, sqliteOnly: true);
        BuildLegacyDatabase(db, upToVersion: "0018");
        Exec(db, """
            INSERT INTO mail_messages(user_id, account_id, folder, uid_validity, uid, direction, received_at, created_at)
                VALUES('nauassist-default', 1, 'INBOX', 1, 1, 'in', '2026-12-01T08:00:00.0000000+00:00', '2026-12-01T08:00:00.0000000+00:00');
            """);

        db.Initialize();

        await using var ctx = db.AppDb.CreateContext();
        (await ctx.MailMessages.SingleAsync()).RulesCheckedAt.Should().NotBeNull(
            "Bestand vor Einführung der Mail-Regeln darf nicht nachträglich umsortiert werden");
    }

    [Fact]
    public async Task Initialize_AdoptsLegacyDatabase_KeepsDataAndRegistersBaseline()
    {
        using var db = new TempSqliteDb(initialize: false, sqliteOnly: true);
        BuildLegacyDatabase(db, upToVersion: "0018");
        Exec(db, """
            INSERT INTO rules(text, days_of_week, time_range_start, time_range_end, hardness, created_at)
                VALUES('Keine Termine vor 9', 31, '00:00', '09:00', 'hard', '2026-05-20T08:00:00.0000000+00:00');
            INSERT INTO messages(session_id, role, content, incomplete, created_at)
                VALUES('default', 'user', 'Hallo', 0, '2026-05-20T08:01:00.0000000+00:00');
            INSERT INTO source_cursors(user_id, source, account_id, cursor, updated_at)
                VALUES('nauassist-default', 'legacy', NULL, 'c-null', '2026-05-20T08:02:00.0000000+00:00');
            INSERT INTO source_cursors(user_id, source, account_id, cursor, updated_at)
                VALUES('nauassist-default', 'imap', 7, 'c-7', '2026-05-20T08:02:00.0000000+00:00');
            INSERT INTO web_push_subscriptions(endpoint, p256dh, auth, created_at, last_used)
                VALUES('https://push.example/1', 'k', 'a', '2026-05-20T08:03:00.0000000+00:00', '');
            UPDATE app_settings SET value = 'mein-modell' WHERE key = 'llm.ollama.model';
            """);

        db.Initialize();
        db.Initialize(); // zweiter Start darf nichts erneut anwenden

        await using (var ctx = db.AppDb.CreateContext())
        {
            (await ctx.Database.GetAppliedMigrationsAsync()).Should().Equal(ctx.Database.GetMigrations())
            .And.Subject.First().Should().EndWith("_Baseline");
            (await ctx.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
            (await ctx.AppSettings.SingleAsync(s => s.Key == "llm.ollama.model")).Value.Should().Be("mein-modell");
            (await ctx.Users.CountAsync()).Should().Be(1, "der Default-User wird nicht doppelt angelegt");
        }

        var user = new UserContextHolder();
        var rule = (await new RuleRepository(db.AppDb).ListAllAsync(Ct)).Should().ContainSingle().Subject;
        rule.Text.Should().Be("Keine Termine vor 9");
        rule.TimeRangeEnd.Should().Be(new TimeOnly(9, 0));
        rule.CreatedAt.Should().Be(DateTimeOffset.Parse("2026-05-20T08:00:00Z"));

        var message = (await new MessageRepository(db.AppDb, user).GetRecentAsync("default", 10, Ct)).Should().ContainSingle().Subject;
        message.Content.Should().Be("Hallo");

        var cursors = new SourceCursorRepository(db.AppDb, user);
        (await cursors.GetAsync("legacy", null, Ct)).Should().Be("c-null", "NULL-Account wird zu 0 und bleibt auffindbar");
        (await cursors.GetAsync("imap", 7, Ct)).Should().Be("c-7");

        var push = (await new PushSubscriptionRepository(db.AppDb, user).ListAsync(Ct)).Should().ContainSingle().Subject;
        push.LastUsed.Should().BeNull("ein leerer Zeitstempel im Altbestand gilt als nicht gesetzt");
    }

    [Fact]
    public void Initialize_AdoptsPartiallyMigratedLegacyDatabase()
    {
        using var db = new TempSqliteDb(initialize: false, sqliteOnly: true);
        BuildLegacyDatabase(db, upToVersion: "0009");

        db.Initialize();

        Tables(db).Should().Contain(["watch_jobs", "mail_messages", "users"]);
        using var ctx = db.AppDb.CreateContext();
        ctx.Database.GetPendingMigrations().Should().BeEmpty();
    }

    [Fact]
    public void Initialize_RepairsDb_WhereMailMigrationWasRecordedAs0017()
    {
        // Zustand nach dem Start mit zwei 0017-Migrationen: Mail-Tabellen da und als "0017"
        // verbucht, Security-Migration (rules.user_id, whatsapp_sessions) nicht gelaufen.
        using var db = new TempSqliteDb(initialize: false, sqliteOnly: true);
        BuildLegacyDatabase(db, upToVersion: "0016");
        Exec(db, DbInitializer.LoadLegacyMigrations().Single(m => m.Version == "0018").Sql);
        Exec(db, "INSERT INTO schema_version(version, applied_at) VALUES('0017', '2026-12-17T14:35:00Z');");
        Exec(db, """
            INSERT INTO rules(text, days_of_week, time_range_start, time_range_end, hardness, created_at)
                VALUES('Keine Termine vor 9', 31, '00:00', '09:00', 'hard', '2026-05-20T08:00:00.0000000+00:00');
            """);

        db.Initialize();

        Read(db, "SELECT name FROM pragma_table_info('rules') WHERE name = 'user_id';").Should().ContainSingle();
        Tables(db).Should().Contain(["whatsapp_sessions", "mail_messages"]);
        Read(db, "SELECT version FROM schema_version WHERE version >= '0017' ORDER BY version;")
            .Should().Equal("0017", "0018", "0019");
        Read(db, "SELECT user_id FROM rules;").Should().Equal("nauassist-default");

        using var fresh = new TempSqliteDb(sqliteOnly: true);
        Columns(db).Should().BeEquivalentTo(Columns(fresh));
        using var ctx = db.AppDb.CreateContext();
        ctx.Database.GetPendingMigrations().Should().BeEmpty();
    }

    [Fact]
    public void LegacyAndFreshDatabases_HaveTheSameSchema()
    {
        using var legacy = new TempSqliteDb(initialize: false, sqliteOnly: true);
        BuildLegacyDatabase(legacy, upToVersion: "0018");
        legacy.Initialize();
        using var fresh = new TempSqliteDb(sqliteOnly: true);

        var legacyColumns = Columns(legacy);
        var freshColumns = Columns(fresh);
        freshColumns.Should().BeEquivalentTo(legacyColumns,
            "EF-Modell und Altbestand müssen dieselben Tabellen, Spalten, NOT-NULL- und Schlüssel-Angaben haben");

        // Jeder Index des EF-Modells muss im Altbestand unter demselben Namen existieren —
        // sonst scheitert eine spätere Migration, die ihn ändert.
        Indexes(legacy).Should().Contain(Indexes(fresh));
    }

    private static void BuildLegacyDatabase(TempSqliteDb db, string upToVersion)
    {
        foreach (var (version, sql) in DbInitializer.LoadLegacyMigrations().OrderBy(m => m.Version))
        {
            if (string.CompareOrdinal(version, upToVersion) > 0) break;
            Exec(db, sql);
            Exec(db, $"INSERT INTO schema_version(version, applied_at) VALUES('{version}', '2026-05-19T00:00:00Z');");
        }
    }

    private static void Exec(TempSqliteDb db, string sql)
    {
        using var conn = new SqliteConnection($"Data Source={db.Path}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static List<string> Read(TempSqliteDb db, string sql)
    {
        using var conn = new SqliteConnection($"Data Source={db.Path}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read()) rows.Add(reader.GetString(0));
        return rows;
    }

    private static List<string> Tables(TempSqliteDb db) =>
        Read(db, "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';");

    private static readonly string[] Bookkeeping = ["schema_version", "__EFMigrationsHistory", "__EFMigrationsLock"];

    /// <summary>
    /// "tabelle.spalte|notnull|pk" je Spalte aller fachlichen Tabellen. Schlüsselspalten zählen
    /// immer als NOT NULL: SQLite meldet alte TEXT-Primärschlüssel ohne ausdrückliches NOT NULL als nullable.
    /// </summary>
    private static List<string> Columns(TempSqliteDb db) =>
        Tables(db).Except(Bookkeeping).SelectMany(table => Read(db,
            $"SELECT '{table}.' || name || '|' || (\"notnull\" OR pk > 0) || '|' || (pk > 0) FROM pragma_table_info('{table}');"))
            .OrderBy(x => x).ToList();

    private static List<string> Indexes(TempSqliteDb db) =>
        Read(db, "SELECT name FROM sqlite_master WHERE type = 'index' AND name NOT LIKE 'sqlite_%';");
}
