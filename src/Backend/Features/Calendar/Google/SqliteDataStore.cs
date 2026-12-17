using System.Text;
using System.Text.Json;
using Dapper;
using Google.Apis.Util.Store;
using NauAssist.Backend.Features.Infrastructure.Persistence;
using NauAssist.Backend.Features.Infrastructure.Security;

namespace NauAssist.Backend.Features.Calendar.Google;

/// <summary>
/// IDataStore-Implementierung für Google.Apis, persistiert in SQLite (Tabelle google_oauth).
/// Serialisiert Werte als UTF-8-JSON, Schlüssel = {typeName}::{key}. Die Werte (OAuth-Access-/
/// Refresh-Tokens) werden verschlüsselt abgelegt.
/// </summary>
public sealed class SqliteDataStore : IDataStore
{
    private readonly AppDb _db;
    private readonly ISecretProtector _secrets;

    /// <param name="secrets">In der App immer per DI gesetzt; <c>null</c> (nur Unit-Tests) = unverschlüsselt.</param>
    public SqliteDataStore(AppDb db, ISecretProtector? secrets = null)
    {
        _db = db;
        _secrets = secrets ?? SecretProtector.None;
    }

    public async Task StoreAsync<T>(string key, T value)
    {
        var combinedKey = MakeKey<T>(key);
        var json = JsonSerializer.Serialize(value);
        var bytes = Encoding.UTF8.GetBytes(_secrets.Protect(json));

        using var conn = _db.OpenConnection();
        await conn.ExecuteAsync(
            @"INSERT INTO google_oauth(key, value, updated_at)
              VALUES(@k, @v, @ts)
              ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at;",
            new { k = combinedKey, v = bytes, ts = DateTimeOffset.UtcNow.ToString("O") });
    }

    public async Task<T> GetAsync<T>(string key)
    {
        var combinedKey = MakeKey<T>(key);

        using var conn = _db.OpenConnection();
        var bytes = await conn.QueryFirstOrDefaultAsync<byte[]?>(
            "SELECT value FROM google_oauth WHERE key = @k;",
            new { k = combinedKey });

        if (bytes is null)
        {
            return default!;
        }

        var json = _secrets.Unprotect(Encoding.UTF8.GetString(bytes));
        // Nicht entschlüsselbar (Key-Ring verloren) ⇒ wie "nicht verbunden" behandeln.
        return string.IsNullOrEmpty(json) ? default! : JsonSerializer.Deserialize<T>(json)!;
    }

    public async Task DeleteAsync<T>(string key)
    {
        var combinedKey = MakeKey<T>(key);

        using var conn = _db.OpenConnection();
        await conn.ExecuteAsync("DELETE FROM google_oauth WHERE key = @k;", new { k = combinedKey });
    }

    public async Task ClearAsync()
    {
        using var conn = _db.OpenConnection();
        await conn.ExecuteAsync("DELETE FROM google_oauth;");
    }

    private static string MakeKey<T>(string key) => $"{typeof(T).FullName}::{key}";
}
