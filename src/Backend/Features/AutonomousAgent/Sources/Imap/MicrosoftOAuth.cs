using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Persistence;
using NauAssist.Backend.Features.Infrastructure.Security;

namespace NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;

/// <summary>Anmeldung bei Microsoft statt Passwort. Das Refresh-Token ist ein Geheimnis wie ein Passwort.</summary>
/// <param name="RenewedAt">Seit wann dieses Refresh-Token gespeichert ist; es verfällt nach etwa 90 Tagen.</param>
public sealed record MicrosoftSignIn(string ClientId, string RefreshToken, DateTimeOffset RenewedAt)
{
    public override string ToString() => $"Microsoft-App {ClientId}";
}

/// <summary>Die Anmeldung am Postfach ging schief. Die Meldung ist für den Nutzer gedacht.</summary>
public sealed class MailLoginException(string message, Exception? inner = null)
    : MailKit.Security.AuthenticationException(message, inner!);

/// <param name="Code">AADSTS-Nummer oder OAuth-Fehlercode von Microsoft.</param>
public sealed class MicrosoftOAuthException(string code, string details) : Exception($"Microsoft: {code} {details}")
{
    public string Code { get; } = code;
}

/// <summary>
/// OAuth für Microsoft-365- und Outlook.com-Postfächer. NauAssist ist dort als „Mobile und
/// Desktopanwendung“ registriert, also ohne Geheimnis; PKCE sichert den Code ab.
/// </summary>
public sealed class MicrosoftOAuth
{
    public const string HttpClientName = "microsoft-login";
    public const string MailScope = "https://outlook.office.com/IMAP.AccessAsUser.All https://outlook.office.com/SMTP.Send";
    public const string SendScope = "https://graph.microsoft.com/Mail.Send";

    private const string ClientIdKey = "mail.microsoft.client_id";
    private static readonly TimeSpan SaveEvery = TimeSpan.FromDays(7);
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly string[] PersonalDomains = ["outlook", "hotmail", "live", "msn"];

    private readonly AppDb _db;
    private readonly ISecretProtector _secrets;
    private readonly IHttpClientFactory _http;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ILogger<MicrosoftOAuth> _logger;
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Until)> _access = new();

    public MicrosoftOAuth(
        AppDb db, ISecretProtector secrets, IHttpClientFactory http, Func<DateTimeOffset> clock, ILogger<MicrosoftOAuth> logger)
    {
        _db = db;
        _secrets = secrets;
        _http = http;
        _clock = clock;
        _logger = logger;
    }

    public async Task<string?> GetClientIdAsync(CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var id = await db.AppSettings.AsNoTracking().Where(s => s.Key == ClientIdKey).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return string.IsNullOrEmpty(id) ? null : id;
    }

    /// <summary>Gilt für neue Anmeldungen; bestehende Postfächer behalten die App, bei der sie angemeldet sind.</summary>
    public async Task SetClientIdAsync(string clientId, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == ClientIdKey, ct);
        if (row is null) db.AppSettings.Add(new AppSettingRow { Key = ClientIdKey, Value = clientId });
        else row.Value = clientId;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Privates Konto (outlook.de, hotmail.com …) statt Microsoft 365.</summary>
    public static bool IsPersonal(string email) => PersonalDomains.Contains(Domain(email).Split('.')[0]);

    public static string LoginUrl(string clientId, string email, string redirectUri, string state, string verifier)
    {
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var query = new (string Key, string Value)[]
        {
            ("client_id", clientId),
            ("response_type", "code"),
            ("response_mode", "query"),
            ("redirect_uri", redirectUri),
            ("scope", $"offline_access {MailScope} {SendScope}"),
            ("state", state),
            ("code_challenge", challenge),
            ("code_challenge_method", "S256"),
            ("login_hint", email),
        };
        return $"{Authority(email)}/authorize?" + string.Join('&', query.Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value)}"));
    }

    public static string NewSecret() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public async Task<MicrosoftSignIn> RedeemAsync(
        string clientId, string email, string code, string redirectUri, string verifier, CancellationToken ct)
    {
        var answer = await TokenAsync(email, ct,
            ("client_id", clientId), ("grant_type", "authorization_code"), ("code", code),
            ("redirect_uri", redirectUri), ("code_verifier", verifier), ("scope", $"offline_access {MailScope}"));
        return new MicrosoftSignIn(clientId, answer.RefreshToken ?? throw new MicrosoftOAuthException("no_refresh_token", ""), _clock());
    }

    /// <param name="accountId">Gespeichertes Postfach: Dort legt Nau ein erneuertes Refresh-Token ab.</param>
    /// <exception cref="MailLoginException">Der Nutzer muss sich neu anmelden.</exception>
    public async Task<string> AccessTokenAsync(ImapCredentials creds, long? accountId, string scope, CancellationToken ct)
    {
        var login = creds.Microsoft!;
        var key = CacheKey(login, scope);
        if (_access.TryGetValue(key, out var known) && known.Until > _clock()) return known.Token;

        TokenAnswer answer;
        try
        {
            answer = await TokenAsync(creds.Username, ct,
                ("client_id", login.ClientId), ("grant_type", "refresh_token"), ("refresh_token", login.RefreshToken),
                ("scope", $"offline_access {scope}"));
        }
        catch (MicrosoftOAuthException ex)
        {
            throw new MailLoginException(
                "Die Anmeldung bei Microsoft gilt nicht mehr. Bitte in den Einstellungen unter E-Mail neu anmelden.", ex);
        }

        foreach (var old in _access.Where(a => a.Value.Until <= _clock())) _access.TryRemove(old.Key, out _);
        // Etwas früher erneuern, damit das Token nicht mitten in der Anmeldung abläuft.
        _access[key] = (answer.AccessToken, _clock().AddSeconds(answer.ExpiresIn).AddMinutes(-5));
        if (accountId is { } id && answer.RefreshToken is { } next && _clock() - login.RenewedAt > SaveEvery)
        {
            await SaveAsync(id, login, next);
        }
        return answer.AccessToken;
    }

    public void Forget(ImapCredentials creds, string scope) => _access.TryRemove(CacheKey(creds.Microsoft!, scope), out _);

    /// <summary>Selten genug, dass offene IMAP-Verbindungen (Schlüssel: Zugangsdaten) davon kaum etwas merken.</summary>
    private async Task SaveAsync(long accountId, MicrosoftSignIn used, string refreshToken)
    {
        try
        {
            await using var db = _db.CreateContext();
            var row = await db.SourceAccounts.FirstOrDefaultAsync(a => a.Id == accountId);
            if (row is null) return;
            var creds = ImapCredentials.Parse(_secrets.Unprotect(row.CredentialsJson, fallback: "{}"));
            // Inzwischen neu angemeldet: Das ist dann das gültige Token.
            if (creds.Microsoft?.RefreshToken != used.RefreshToken) return;
            row.CredentialsJson = _secrets.Protect((creds with { Microsoft = used with { RefreshToken = refreshToken, RenewedAt = _clock() } }).ToJson());
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            // Das bisherige Token gilt weiter; beim nächsten Mal klappt es.
            _logger.LogWarning(ex, "Erneuertes Microsoft-Token für Postfach {Id} nicht gespeichert.", accountId);
        }
    }

    private async Task<TokenAnswer> TokenAsync(string email, CancellationToken ct, params (string Key, string Value)[] form)
    {
        using var content = new FormUrlEncodedContent(form.Select(f => KeyValuePair.Create(f.Key, f.Value)));
        using var response = await _http.CreateClient(HttpClientName).PostAsync($"{Authority(email)}/token", content, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        // Störung bei Microsoft: kein Grund, den Nutzer neu anmelden zu lassen.
        if (response.StatusCode >= HttpStatusCode.InternalServerError || response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new HttpRequestException($"Microsoft-Anmeldung: HTTP {(int)response.StatusCode}.");
        }
        using var json = JsonDocument.Parse(body);
        string? Text(string name) => json.RootElement.TryGetProperty(name, out var v) ? v.GetString() : null;
        if (!response.IsSuccessStatusCode)
        {
            throw new MicrosoftOAuthException(ErrorCode(Text("error"), Text("error_description")), Text("error_description") ?? "");
        }
        return new TokenAnswer(
            Text("access_token") ?? throw new MicrosoftOAuthException("no_access_token", ""),
            Text("refresh_token"),
            json.RootElement.TryGetProperty("expires_in", out var s) ? s.GetInt32() : 3600);
    }

    /// <summary>Die AADSTS-Nummer sagt genauer als der OAuth-Code, woran es liegt.</summary>
    public static string ErrorCode(string? error, string? description)
    {
        var at = description?.IndexOf("AADSTS", StringComparison.Ordinal) ?? -1;
        return at < 0 ? error ?? "unknown" : new string(description![at..].TakeWhile(char.IsAsciiLetterOrDigit).ToArray());
    }

    /// <summary>Die Mail-Domain bestimmt die Organisation: So geht auch eine App, die nur für diese registriert ist.</summary>
    private static string Authority(string email) =>
        $"https://login.microsoftonline.com/{(IsPersonal(email) ? "consumers" : Uri.EscapeDataString(Domain(email)))}/oauth2/v2.0";

    private static string Domain(string email) => email[(email.LastIndexOf('@') + 1)..].Trim().ToLowerInvariant();

    private static string CacheKey(MicrosoftSignIn login, string scope) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{login.RefreshToken}|{scope}")));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record TokenAnswer(string AccessToken, string? RefreshToken, int ExpiresIn);
}
