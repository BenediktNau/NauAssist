using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Options;

namespace NauAssist.Backend.Features.Infrastructure.Persistence;

public enum DbProvider
{
    Sqlite,
    Postgres,
}

public sealed class PersistenceOptions
{
    /// <summary>"sqlite" (Default) oder "postgres".</summary>
    public string Provider { get; set; } = "sqlite";

    /// <summary>Pfad der SQLite-Datei (nur Provider sqlite).</summary>
    public string DatabasePath { get; set; } = "./data/nauassist.db";

    /// <summary>Connection-String (nur Provider postgres), z.B. "Host=db;Database=nauassist;Username=…;Password=…".</summary>
    public string? ConnectionString { get; set; }
}

/// <summary>
/// Zentrale Fabrik für Datenbank-Kontexte. Repositories öffnen pro Operation einen kurzlebigen
/// Kontext (<see cref="CreateContext"/>) — so teilen sich Hintergrund-Dienste, Singletons und
/// parallele Requests nie einen Kontext.
/// </summary>
public sealed class AppDb
{
    private readonly DbContextOptions<SqliteNauAssistDbContext>? _sqlite;
    private readonly DbContextOptions<PostgresNauAssistDbContext>? _postgres;

    public DbProvider Provider { get; }

    /// <summary>Pfad der SQLite-Datei; null bei PostgreSQL.</summary>
    public string? DatabasePath { get; }

    public AppDb(IOptions<PersistenceOptions> options)
    {
        var o = options.Value;
        Provider = ParseProvider(o.Provider);

        if (Provider == DbProvider.Postgres)
        {
            if (string.IsNullOrWhiteSpace(o.ConnectionString))
            {
                throw new InvalidOperationException(
                    "Persistence:Provider=postgres braucht Persistence:ConnectionString.");
            }
            _postgres = new DbContextOptionsBuilder<PostgresNauAssistDbContext>()
                .UseNpgsql(o.ConnectionString)
                .Options;
            return;
        }

        var path = Path.GetFullPath(o.DatabasePath);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        DatabasePath = path;
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            ForeignKeys = true,
        }.ToString();
        _sqlite = new DbContextOptionsBuilder<SqliteNauAssistDbContext>()
            .UseSqlite(connectionString)
            .Options;
    }

    public NauAssistDbContext CreateContext() => Provider == DbProvider.Postgres
        ? new PostgresNauAssistDbContext(_postgres!)
        : new SqliteNauAssistDbContext(_sqlite!);

    private static DbProvider ParseProvider(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" or "sqlite" => DbProvider.Sqlite,
        "postgres" or "postgresql" or "npgsql" => DbProvider.Postgres,
        _ => throw new InvalidOperationException(
            $"Unbekannter Persistence:Provider '{value}' (erlaubt: sqlite, postgres)."),
    };
}

// Design-Time-Fabriken für `dotnet ef migrations add --context …` — brauchen keine echte Datenbank.
internal sealed class SqliteDesignTimeFactory : IDesignTimeDbContextFactory<SqliteNauAssistDbContext>
{
    public SqliteNauAssistDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<SqliteNauAssistDbContext>().UseSqlite("Data Source=design-time.db").Options);
}

internal sealed class PostgresDesignTimeFactory : IDesignTimeDbContextFactory<PostgresNauAssistDbContext>
{
    public PostgresNauAssistDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<PostgresNauAssistDbContext>().UseNpgsql("Host=design-time").Options);
}
