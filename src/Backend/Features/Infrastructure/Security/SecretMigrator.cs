using System.Text;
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
        using var db = _db.CreateContext();
        var count = 0;
        var keys = SecretSettingKeys.ToArray();

        foreach (var row in db.AppSettings.Where(s => keys.Contains(s.Key)).ToList())
        {
            if (string.IsNullOrEmpty(row.Value) || SecretProtector.IsProtected(row.Value)) continue;
            row.Value = _protector.Protect(row.Value);
            count++;
        }

        foreach (var row in db.UserSettings.Where(s => keys.Contains(s.Key)).ToList())
        {
            if (string.IsNullOrEmpty(row.Value) || SecretProtector.IsProtected(row.Value)) continue;
            row.Value = _protector.Protect(row.Value);
            count++;
        }

        foreach (var row in db.SourceAccounts.ToList())
        {
            if (string.IsNullOrEmpty(row.CredentialsJson) || SecretProtector.IsProtected(row.CredentialsJson)) continue;
            row.CredentialsJson = _protector.Protect(row.CredentialsJson);
            count++;
        }

        foreach (var row in db.GoogleOAuth.ToList())
        {
            var text = Encoding.UTF8.GetString(row.Value);
            if (string.IsNullOrEmpty(text) || SecretProtector.IsProtected(text)) continue;
            row.Value = Encoding.UTF8.GetBytes(_protector.Protect(text));
            count++;
        }

        // SaveChanges schreibt alle Änderungen in einer Transaktion.
        db.SaveChanges();

        if (count > 0)
        {
            _logger.LogInformation("{Count} bisher im Klartext gespeicherte Geheimnisse wurden verschlüsselt.", count);
        }
    }
}
