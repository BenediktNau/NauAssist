using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace NauAssist.Backend.Tests.Helpers;

public class TestAppFactory : WebApplicationFactory<Program>
{
    private readonly string _dbPath;
    private readonly (string Database, string ConnectionString)? _postgres = TestPostgres.CreateDatabase();

    public TestAppFactory()
    {
        _dbPath = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"nauassist-integration-{Guid.NewGuid():N}.db");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration(cfg =>
        {
            cfg.AddInMemoryCollection(_postgres is null
                ? new Dictionary<string, string?>
                {
                    ["Persistence:DatabasePath"] = _dbPath,
                }
                : new Dictionary<string, string?>
                {
                    ["Persistence:Provider"] = "postgres",
                    ["Persistence:ConnectionString"] = _postgres.Value.ConnectionString,
                });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try
        {
            if (_postgres is not null) TestPostgres.DropDatabase(_postgres.Value.Database);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(_dbPath)) File.Delete(_dbPath);
        }
        catch { /* OS-Aufräumung übernimmt im Notfall */ }
    }
}
