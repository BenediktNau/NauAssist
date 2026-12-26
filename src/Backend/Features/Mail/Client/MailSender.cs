using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;

namespace NauAssist.Backend.Features.Mail.Client;

public interface IMailSender
{
    /// <summary>Verschickt die Nachricht. Kehrt erst zurück, wenn der Server sie angenommen hat.</summary>
    Task SendAsync(SourceAccount account, MimeMessage message, CancellationToken ct);
}

public sealed class SmtpMailSender : IMailSender
{
    private readonly ILogger<SmtpMailSender> _logger;

    public SmtpMailSender(ILogger<SmtpMailSender> logger) => _logger = logger;

    public async Task SendAsync(SourceAccount account, MimeMessage message, CancellationToken ct)
    {
        var creds = ImapCredentials.Parse(account.CredentialsJson);
        using var smtp = new SmtpClient { Timeout = 60_000 };
        await smtp.ConnectAsync(
            creds.SmtpHost,
            creds.SmtpPort,
            creds.SmtpStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect,
            ct);
        await smtp.AuthenticateAsync(creds.Username, creds.Password, ct);
        await smtp.SendAsync(message, ct);
        try
        {
            await smtp.DisconnectAsync(true, ct);
        }
        catch (Exception ex)
        {
            // Die Mail ist angenommen — ein Fehler beim Abmelden darf keinen zweiten Versand auslösen.
            _logger.LogDebug(ex, "SMTP-Abmeldung fehlgeschlagen.");
        }
    }
}
