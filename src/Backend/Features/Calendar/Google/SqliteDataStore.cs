using System.Text;
using System.Text.Json;
using Google.Apis.Util.Store;
using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Calendar.Google;

/// <summary>
/// IDataStore-Implementierung für Google.Apis, persistiert in der App-Datenbank (Tabelle google_oauth).
/// Serialisiert Werte als UTF-8-JSON, Schlüssel = {typeName}::{key}.
/// (Der Klassenname ist historisch — die Ablage läuft über EF Core und ist nicht an SQLite gebunden.)
/// </summary>
public sealed class SqliteDataStore : IDataStore
{
    private readonly AppDb _db;

    public SqliteDataStore(AppDb db)
    {
        _db = db;
    }

    public async Task StoreAsync<T>(string key, T value)
    {
        var combinedKey = MakeKey<T>(key);
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value));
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

        return JsonSerializer.Deserialize<T>(Encoding.UTF8.GetString(bytes))!;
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
