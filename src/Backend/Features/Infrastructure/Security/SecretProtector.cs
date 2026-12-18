using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace NauAssist.Backend.Features.Infrastructure.Security;

/// <summary>
/// Verschlüsselt Geheimnisse (Passwörter, Tokens, API-Keys), bevor sie in SQLite landen.
/// Verschlüsselte Werte tragen das Präfix <see cref="SecretProtector.Prefix"/>; Werte ohne
/// Präfix gelten als Klartext-Bestand und werden unverändert gelesen (und beim Start durch
/// <see cref="SecretMigrator"/> nachverschlüsselt).
/// </summary>
public interface ISecretProtector
{
    string Protect(string plaintext);

    /// <summary>
    /// Entschlüsselt. Ist der Wert nicht (mehr) entschlüsselbar — z.B. weil der Key-Ring
    /// verloren ging —, wird <paramref name="fallback"/> geliefert statt zu werfen: das
    /// Feature gilt dann als "nicht konfiguriert" und der User muss das Geheimnis neu eingeben.
    /// </summary>
    string Unprotect(string stored, string fallback = "");
}

public sealed class SecretProtector : ISecretProtector
{
    public const string Prefix = "enc:v1:";
    private const string Purpose = "NauAssist.Secrets.v1";

    /// <summary>Durchreicher ohne Verschlüsselung — ausschließlich für Unit-Tests ohne DI.</summary>
    public static ISecretProtector None { get; } = new PassthroughProtector();

    private readonly IDataProtector _protector;
    private readonly ILogger<SecretProtector> _logger;

    public SecretProtector(IDataProtectionProvider provider, ILogger<SecretProtector> logger)
    {
        _protector = provider.CreateProtector(Purpose);
        _logger = logger;
    }

    public static bool IsProtected(string? stored) =>
        stored is not null && stored.StartsWith(Prefix, StringComparison.Ordinal);

    public string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return plaintext;
        return Prefix + _protector.Protect(plaintext);
    }

    public string Unprotect(string stored, string fallback = "")
    {
        if (string.IsNullOrEmpty(stored) || !IsProtected(stored)) return stored;

        try
        {
            return _protector.Unprotect(stored[Prefix.Length..]);
        }
        catch (CryptographicException ex)
        {
            _logger.LogError(ex,
                "Ein gespeichertes Geheimnis konnte nicht entschlüsselt werden (Key-Ring verloren oder gewechselt?). " +
                "Der Wert wird als nicht gesetzt behandelt und muss neu eingegeben werden.");
            return fallback;
        }
    }

    private sealed class PassthroughProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;
        public string Unprotect(string stored, string fallback = "") => stored;
    }
}
