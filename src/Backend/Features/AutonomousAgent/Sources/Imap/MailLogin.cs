using MailKit;
using MailKit.Security;

namespace NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;

/// <summary>Meldet IMAP- und SMTP-Verbindungen an: mit Passwort oder über Microsoft.</summary>
public sealed class MailLogin
{
    private readonly MicrosoftOAuth _microsoft;

    public MailLogin(MicrosoftOAuth microsoft) => _microsoft = microsoft;

    public async Task AuthenticateAsync(IMailService client, ImapCredentials creds, long? accountId, CancellationToken ct)
    {
        try
        {
            if (creds.Microsoft is null)
            {
                await client.AuthenticateAsync(creds.Username, creds.Password, ct);
                return;
            }
            var token = await _microsoft.AccessTokenAsync(creds, accountId, MicrosoftOAuth.MailScope, ct);
            await client.AuthenticateAsync(new SaslMechanismOAuth2(creds.Username, token), ct);
        }
        catch (AuthenticationException ex) when (ex is not MailLoginException)
        {
            if (creds.Microsoft is not null) _microsoft.Forget(creds, MicrosoftOAuth.MailScope);
            if (Hint(creds) is { } hint) throw new MailLoginException(hint, ex);
            throw;
        }
    }

    /// <summary>Bei diesen Anbietern liegt es fast nie am vertippten Passwort.</summary>
    internal static string? Hint(ImapCredentials creds)
    {
        if (creds.Microsoft is not null)
        {
            return "Microsoft lässt NauAssist nicht an dieses Postfach. Warst du mit der richtigen Adresse angemeldet, muss der Admin eurer Organisation IMAP dafür erlauben.";
        }
        bool On(params string[] hosts) => hosts.Any(h =>
            creds.ImapHost.Trim().Equals(h, StringComparison.OrdinalIgnoreCase)
            || creds.ImapHost.Trim().EndsWith("." + h, StringComparison.OrdinalIgnoreCase));
        if (On("office365.com", "outlook.com"))
        {
            return "Microsoft erlaubt hier keine Anmeldung mit Passwort mehr. Bitte „Mit Microsoft anmelden“ nehmen.";
        }
        if (On("gmail.com", "googlemail.com"))
        {
            return "Google hat die Anmeldung abgelehnt. Dein normales Passwort geht hier nicht, nur ein App-Passwort von myaccount.google.com/apppasswords.";
        }
        return null;
    }
}
