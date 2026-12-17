using System.Text;
using Dapper;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Infrastructure.Security;

/// <summary>
/// Verschlüsselt beim Start einmalig alle Geheimnisse, die noch im Klartext in der DB liegen
/// (Bestand aus Versionen vor der Verschlüsselung). Idempotent: bereits verschlüsselte Werte
/// (Präfix <see cref="SecretProtector.Prefix"/>) werden übersprungen.
/// </summary>
public sealed class SecretMigrator
{
    /// <summary>Settings-Keys (app_settings + user_settings), deren Wert ein Geheimnis ist.</summary>
    public static readonly IReadOnlyCollection<string> SecretSettingKeys =
    [
        "ollama.api_key",
        "calendar.google.client_secret",
        "push.vapid_private_key",
        "push.pushover_token",
        "push.pushover_user_key",
    ];

    private readonly AppDb _db;
    private readonly ISecretProtector _protector;
    private readonly ILogger<SecretMigrator> _logger;

    public SecretMigrator(AppDb db, ISecretProtector protector, ILogger<SecretMigrator> logger)
    {
        _db = db;
        _protector = protector;
        _logger = logger;
    }

    public void EncryptExisting()
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        var count = 0;

        foreach (var (key, value) in conn.Query<(string Key, string Value)>(
                     "SELECT key, value FROM app_settings WHERE key IN @keys;",
                     new { keys = SecretSettingKeys }, tx).ToList())
        {
            if (string.IsNullOrEmpty(value) || SecretProtector.IsProtected(value)) continue;
            conn.Execute("UPDATE app_settings SET value = @v WHERE key = @key;",
                new { v = _protector.Protect(value), key }, tx);
            count++;
        }

        foreach (var (userId, key, value) in conn.Query<(string UserId, string Key, string Value)>(
                     "SELECT user_id, key, value FROM user_settings WHERE key IN @keys;",
                     new { keys = SecretSettingKeys }, tx).ToList())
        {
            if (string.IsNullOrEmpty(value) || SecretProtector.IsProtected(value)) continue;
            conn.Execute("UPDATE user_settings SET value = @v WHERE user_id = @userId AND key = @key;",
                new { v = _protector.Protect(value), userId, key }, tx);
            count++;
        }

        foreach (var (id, json) in conn.Query<(long Id, string Json)>(
                     "SELECT id, credentials_json FROM source_accounts;", transaction: tx).ToList())
        {
            if (string.IsNullOrEmpty(json) || SecretProtector.IsProtected(json)) continue;
            conn.Execute("UPDATE source_accounts SET credentials_json = @v WHERE id = @id;",
                new { v = _protector.Protect(json), id }, tx);
            count++;
        }

        foreach (var (key, bytes) in conn.Query<(string Key, byte[] Value)>(
                     "SELECT key, value FROM google_oauth;", transaction: tx).ToList())
        {
            var text = Encoding.UTF8.GetString(bytes);
            if (string.IsNullOrEmpty(text) || SecretProtector.IsProtected(text)) continue;
            conn.Execute("UPDATE google_oauth SET value = @v WHERE key = @key;",
                new { v = Encoding.UTF8.GetBytes(_protector.Protect(text)), key }, tx);
            count++;
        }

        tx.Commit();

        if (count > 0)
        {
            _logger.LogInformation("{Count} bisher im Klartext gespeicherte Geheimnisse wurden verschlüsselt.", count);
        }
    }
}
