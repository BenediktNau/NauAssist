using System.Net;
using System.Net.Http.Headers;
using System.Text;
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
    private readonly MailLogin _login;
    private readonly MicrosoftMailSender _microsoft;
    private readonly ILogger<SmtpMailSender> _logger;

    public SmtpMailSender(MailLogin login, MicrosoftMailSender microsoft, ILogger<SmtpMailSender> logger)
    {
        _login = login;
        _microsoft = microsoft;
        _logger = logger;
    }

    public async Task SendAsync(SourceAccount account, MimeMessage message, CancellationToken ct)
    {
        var creds = ImapCredentials.Parse(account.CredentialsJson);
        using var smtp = new SmtpClient { Timeout = 60_000 };
        try
        {
            await smtp.ConnectAsync(
                creds.SmtpHost,
                creds.SmtpPort,
                creds.SmtpStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect,
                ct);
            await _login.AuthenticateAsync(smtp, creds, account.Id, ct);
        }
        catch (MailLoginException ex) when (creds.Microsoft is not null)
        {
            // Viele Organisationen haben SMTP abgeschaltet (Microsoft-Standard). Verschickt ist hier noch nichts.
            _logger.LogInformation(ex, "SMTP bei Microsoft abgelehnt, Versand über Microsoft Graph.");
            await _microsoft.SendAsync(creds, account.Id, message, ct);
            return;
        }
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

/// <summary>Versand über Microsoft Graph. Nimmt nur kleine Mails an, deshalb hat SMTP Vorrang.</summary>
public sealed class MicrosoftMailSender
{
    private const string SendUrl = "https://graph.microsoft.com/v1.0/me/sendMail";

    /// <summary>Graph nimmt je Anfrage höchstens 4 MB an.</summary>
    private const int MaxRequestBytes = 4_000_000;

    private readonly MicrosoftOAuth _oauth;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<MicrosoftMailSender> _logger;

    public MicrosoftMailSender(MicrosoftOAuth oauth, IHttpClientFactory http, ILogger<MicrosoftMailSender> logger)
    {
        _oauth = oauth;
        _http = http;
        _logger = logger;
    }

    public async Task SendAsync(ImapCredentials creds, long accountId, MimeMessage message, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await message.WriteToAsync(buffer, ct);
        var body = Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length);
        if (body.Length > MaxRequestBytes) throw TooLarge();

        var token = await _oauth.AccessTokenAsync(creds, accountId, MicrosoftOAuth.SendScope, ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, SendUrl)
        {
            Content = new StringContent(body, Encoding.ASCII, "text/plain"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.CreateClient(MicrosoftOAuth.HttpClientName).SendAsync(request, ct);
        if (response.IsSuccessStatusCode) return;

        _logger.LogWarning("Microsoft Graph sendMail: HTTP {Status} {Body}", (int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        if (response.StatusCode == HttpStatusCode.RequestEntityTooLarge) throw TooLarge();
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            _oauth.Forget(creds, MicrosoftOAuth.SendScope);
            throw new MailLoginException("Microsoft erlaubt NauAssist nicht, von diesem Postfach zu senden. Das muss der Admin eurer Organisation freigeben.");
        }
        throw new HttpRequestException($"Microsoft Graph sendMail: HTTP {(int)response.StatusCode}.");
    }

    private static ArgumentException TooLarge() =>
        new("Die Mail ist zu groß: Über Microsoft gehen hier zusammen nur etwa 2 MB Anhänge.");
}
