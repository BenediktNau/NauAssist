using System.Text.Json;

namespace NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;

public sealed record ImapCredentials
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    public string ImapHost { get; init; } = "";
    public int ImapPort { get; init; } = 993;
    public bool ImapSsl { get; init; } = true;
    public string SmtpHost { get; init; } = "";
    public int SmtpPort { get; init; } = 587;
    public bool SmtpStartTls { get; init; } = true;
    public string Username { get; init; } = "";
    public string Password { get; init; } = "";
    /// <summary>Gesetzt, wenn die Anmeldung über Microsoft läuft; dann gibt es kein Passwort.</summary>
    public MicrosoftSignIn? Microsoft { get; init; }
    public string? FromAddress { get; init; }
    public string? FromName { get; init; }

    public string EffectiveFromAddress => string.IsNullOrWhiteSpace(FromAddress) ? Username : FromAddress;

    /// <summary>Zugang zu einem Microsoft-Postfach; Server und Ports stehen fest.</summary>
    public static ImapCredentials ForMicrosoft(string email, MicrosoftSignIn login, string? fromName) => new()
    {
        ImapHost = "outlook.office365.com",
        SmtpHost = MicrosoftOAuth.IsPersonal(email) ? "smtp-mail.outlook.com" : "smtp.office365.com",
        Username = email,
        Microsoft = login,
        FromName = fromName,
    };

    public string ToJson() => JsonSerializer.Serialize(this, WebJson);

    // Ein Record gibt sonst alles aus, auch Passwort und Token.
    public override string ToString() => $"{Username} @ {ImapHost}";

    public static ImapCredentials Parse(string credentialsJson)
    {
        var parsed = JsonSerializer.Deserialize<ImapCredentials>(
            credentialsJson,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (parsed is null
            || string.IsNullOrWhiteSpace(parsed.ImapHost)
            || string.IsNullOrWhiteSpace(parsed.SmtpHost)
            || string.IsNullOrWhiteSpace(parsed.Username)
            || (parsed.Microsoft is null && string.IsNullOrWhiteSpace(parsed.Password)))
        {
            throw new ArgumentException("IMAP-Credentials unvollständig (host/username/password erforderlich).");
        }
        return parsed;
    }
}
