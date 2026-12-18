using System.Text;
using AwesomeAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.Calendar.Google;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Security;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Infrastructure.Security;

/// <summary>Geheimnisse dürfen nie im Klartext in der SQLite-Datei landen.</summary>
public sealed class SecretProtectionTests
{
    private static SecretProtector NewProtector(IDataProtectionProvider? provider = null) =>
        new(provider ?? new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);

    [Fact]
    public void Protect_Roundtrip_UndPraefix()
    {
        var p = NewProtector();

        var stored = p.Protect("geheim");

        stored.Should().StartWith(SecretProtector.Prefix);
        stored.Should().NotContain("geheim");
        p.Unprotect(stored).Should().Be("geheim");
    }

    [Fact]
    public void Unprotect_KlartextBestand_BleibtLesbar()
    {
        NewProtector().Unprotect("alt-im-klartext").Should().Be("alt-im-klartext");
    }

    [Fact]
    public void Protect_LeererWert_BleibtLeer()
    {
        NewProtector().Protect("").Should().BeEmpty();
    }

    [Fact]
    public void Unprotect_MitFremdemKeyRing_LiefertFallbackStattException()
    {
        var stored = NewProtector().Protect("geheim");

        NewProtector().Unprotect(stored, fallback: "{}").Should().Be("{}");
    }

    [Fact]
    public async Task Repositories_SpeichernGeheimnisseVerschluesselt()
    {
        using var temp = new TempSqliteDb();
        var protector = NewProtector();
        var user = new UserContextHolder();
        var settings = new AppSettingsRepository(temp.AppDb, user, protector);
        var accounts = new SourceAccountRepository(temp.AppDb, user, protector);
        var oauth = new SqliteDataStore(temp.AppDb, protector);

        await settings.SetOllamaAsync(new OllamaUserSettings("http://x", "ollama-key-123", 4096, 0.1), CancellationToken.None);
        await settings.SetPushoverAsync(new PushoverSettings("po-token-123", "po-user-123"), CancellationToken.None);
        await settings.SetGoogleCredentialsAsync(new GoogleCredentials("client-id", "google-secret-123"), CancellationToken.None);
        await settings.SetVapidAsync(new VapidSettings("pub", "vapid-private-123", "mailto:a@b.c"), CancellationToken.None);
        var account = await accounts.AddAsync("imap", "Mail", """{"password":"imap-pass-123"}""", [], DateTimeOffset.UtcNow, CancellationToken.None);
        await oauth.StoreAsync("user", new Dictionary<string, string> { ["refresh_token"] = "refresh-123" });

        // Rohdaten: keines der Geheimnisse darf im Klartext auftauchen.
        using (var db = temp.AppDb.CreateContext())
        {
            var raw = string.Join("\n",
                db.AppSettings.Select(s => s.Value).ToList()
                    .Concat(db.UserSettings.Select(s => s.Value).ToList())
                    .Concat(db.SourceAccounts.Select(a => a.CredentialsJson).ToList())
                    .Concat(db.GoogleOAuth.Select(o => o.Value).ToList().Select(Encoding.UTF8.GetString)));

            foreach (var secret in new[]
                     {
                         "ollama-key-123", "po-token-123", "po-user-123", "google-secret-123",
                         "vapid-private-123", "imap-pass-123", "refresh-123",
                     })
            {
                raw.Should().NotContain(secret);
            }
        }

        // Über die Repositories bleibt alles lesbar.
        (await settings.GetOllamaAsync(CancellationToken.None)).ApiKey.Should().Be("ollama-key-123");
        (await settings.GetPushoverAsync(CancellationToken.None)).Token.Should().Be("po-token-123");
        (await settings.GetGoogleCredentialsAsync(CancellationToken.None))!.ClientSecret.Should().Be("google-secret-123");
        (await settings.GetVapidAsync(CancellationToken.None)).PrivateKey.Should().Be("vapid-private-123");
        (await accounts.GetAsync(account.Id, CancellationToken.None))!.CredentialsJson.Should().Contain("imap-pass-123");
        (await oauth.GetAsync<Dictionary<string, string>>("user"))["refresh_token"].Should().Be("refresh-123");
    }

    [Fact]
    public async Task Migrator_VerschluesseltKlartextBestand_Idempotent()
    {
        using var temp = new TempSqliteDb();
        var user = new UserContextHolder();

        // Bestand aus einer Version ohne Verschlüsselung (Repos ohne Protector).
        var legacySettings = new AppSettingsRepository(temp.AppDb, user);
        await legacySettings.SetOllamaAsync(new OllamaUserSettings("http://x", "alt-key", 4096, 0.1), CancellationToken.None);
        await legacySettings.SetPushoverAsync(new PushoverSettings("alt-token", "alt-user"), CancellationToken.None);
        var legacyAccounts = new SourceAccountRepository(temp.AppDb, user);
        var account = await legacyAccounts.AddAsync("imap", "Mail", """{"password":"alt-pass"}""", [], DateTimeOffset.UtcNow, CancellationToken.None);
        await new SqliteDataStore(temp.AppDb).StoreAsync("user", "alt-oauth");

        var protector = NewProtector();
        var migrator = new SecretMigrator(temp.AppDb, protector, NullLogger<SecretMigrator>.Instance);
        migrator.EncryptExisting();
        migrator.EncryptExisting(); // zweiter Lauf darf nichts doppelt verschlüsseln

        using (var db = temp.AppDb.CreateContext())
        {
            db.UserSettings.Single(x => x.Key == "ollama.api_key").Value
                .Should().StartWith(SecretProtector.Prefix);
            db.UserSettings.Single(x => x.Key == "push.pushover_token").Value
                .Should().StartWith(SecretProtector.Prefix);
            db.SourceAccounts.Single().CredentialsJson
                .Should().StartWith(SecretProtector.Prefix);
            Encoding.UTF8.GetString(db.GoogleOAuth.Single().Value)
                .Should().StartWith(SecretProtector.Prefix);
            // Nicht-geheime Settings bleiben unangetastet.
            db.UserSettings.Single(x => x.Key == "ollama.host").Value.Should().Be("http://x");
        }

        var settings = new AppSettingsRepository(temp.AppDb, user, protector);
        (await settings.GetOllamaAsync(CancellationToken.None)).ApiKey.Should().Be("alt-key");
        (await settings.GetPushoverAsync(CancellationToken.None)).UserKey.Should().Be("alt-user");
        (await new SourceAccountRepository(temp.AppDb, user, protector).GetAsync(account.Id, CancellationToken.None))!
            .CredentialsJson.Should().Contain("alt-pass");
        (await new SqliteDataStore(temp.AppDb, protector).GetAsync<string>("user")).Should().Be("alt-oauth");
    }
}
