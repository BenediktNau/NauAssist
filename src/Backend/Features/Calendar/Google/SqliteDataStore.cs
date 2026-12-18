using System.Text;
using System.Text.Json;
using Google.Apis.Util.Store;
using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Persistence;
using NauAssist.Backend.Features.Infrastructure.Security;

namespace NauAssist.Backend.Features.Calendar.Google;

/// <summary>
/// IDataStore-Implementierung für Google.Apis, persistiert in der App-Datenbank (Tabelle google_oauth).
/// Serialisiert Werte als UTF-8-JSON, Schlüssel = {typeName}::{key}. Die Werte (OAuth-Access-/
/// Refresh-Tokens) werden verschlüsselt abgelegt.
/// (Der Klassenname ist historisch — die Ablage läuft über EF Core und ist nicht an SQLite gebunden.)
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
        var bytes = Encoding.UTF8.GetBytes(_secrets.Protect(JsonSerializer.Serialize(value)));
        var now = DateTimeOffset.UtcNow;

        await using var db = _db.CreateContext();
        var row = await db.GoogleOAuth.FirstOrDefaultAsync(x => x.Key == combinedKey);
        if (row is null)
        {
            db.GoogleOAuth.Add(new GoogleOAuthRow { Key = combinedKey, Value = bytes, UpdatedAt = now });
        }
        else
        {
            row.Value = bytes;
            row.UpdatedAt = now;
        }
        await db.SaveChangesAsync();
    }

    public async Task<T> GetAsync<T>(string key)
    {
        var combinedKey = MakeKey<T>(key);

        await using var db = _db.CreateContext();
        var bytes = await db.GoogleOAuth.AsNoTracking()
            .Where(x => x.Key == combinedKey)
            .Select(x => x.Value)
            .FirstOrDefaultAsync();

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

        await using var db = _db.CreateContext();
        await db.GoogleOAuth.Where(x => x.Key == combinedKey).ExecuteDeleteAsync();
    }

    public async Task ClearAsync()
    {
        await using var db = _db.CreateContext();
        await db.GoogleOAuth.ExecuteDeleteAsync();
    }

    private static string MakeKey<T>(string key) => $"{typeof(T).FullName}::{key}";
}
