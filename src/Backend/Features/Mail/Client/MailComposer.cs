using System.Net;
using MimeKit;
using MimeKit.Utils;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;
using NauAssist.Backend.Features.Mail.Newsletters;

namespace NauAssist.Backend.Features.Mail.Client;

/// <summary>Baut die ausgehenden Nachrichten des Mail-Clients und der Weiterleitungs-Regeln.</summary>
public static class MailComposer
{
    /// <summary>Kennzeichnet automatische Weiterleitungen; solche Mails leitet keine Regel erneut weiter.</summary>
    public const string ForwardedHeader = "X-NauAssist-Forwarded";

    public static MimeMessage Build(SourceAccount account, MailDraft draft, MimeMessage? original)
    {
        var message = NewMessage(account);
        AddAll(message.To, draft.Content.To);
        AddAll(message.Cc, draft.Content.Cc);
        AddAll(message.Bcc, draft.Content.Bcc);
        if (message.To.Count + message.Cc.Count + message.Bcc.Count == 0)
        {
            throw new ArgumentException("Kein Empfänger angegeben.");
        }
        message.Subject = OneLine(draft.Content.Subject);

        if (draft.Content.Mode == MailDraftModes.Reply && draft.Content.RefMessageId is { Length: > 0 } reference)
        {
            message.InReplyTo = reference;
            foreach (var r in draft.Content.RefReferences ?? []) message.References.Add(r);
            if (!message.References.Contains(reference)) message.References.Add(reference);
        }

        var html = MailHtml.SanitizeOutgoing(draft.Content.BodyHtml);
        var body = new BodyBuilder { HtmlBody = html, TextBody = MailHtml.ToText(html) };
        foreach (var a in draft.Content.Attachments ?? [])
        {
            body.Attachments.Add(OneLine(a.FileName), Convert.FromBase64String(a.Base64), ParseType(a.ContentType));
        }
        if (draft.Content.Mode == MailDraftModes.Forward && draft.Content.ForwardAttachments && original is not null)
        {
            CopyAttachments(original, body);
        }
        message.Body = body.ToMessageBody();
        return message;
    }

    /// <summary>Automatische Weiterleitung einer Regel: Originaltext samt Anhängen, klar gekennzeichnet.</summary>
    public static MimeMessage BuildRuleForward(SourceAccount account, MimeMessage original, string to, string ruleName)
    {
        var message = NewMessage(account);
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = OneLine("WG: " + original.Subject);
        message.Headers.Add(ForwardedHeader, "1");
        message.Headers.Add("Auto-Submitted", "auto-generated");

        var intro = $"Automatisch weitergeleitet (Regel „{ruleName}“)\n\n" +
                    "---------- Weitergeleitete Nachricht ----------\n" +
                    $"Von: {original.From}\nDatum: {original.Date:dd.MM.yyyy HH:mm}\n" +
                    $"Betreff: {original.Subject}\nAn: {original.To}\n\n";
        var body = new BodyBuilder
        {
            TextBody = intro + (original.TextBody ?? MailHtml.ToText(original.HtmlBody ?? "")),
        };
        if (original.HtmlBody is { } html)
        {
            body.HtmlBody = $"<div style=\"white-space:pre-line\">{WebUtility.HtmlEncode(intro)}</div>{html}";
            // Eingebettete Bilder (cid:) mitnehmen, sonst bleibt der HTML-Teil lückenhaft.
            foreach (var part in original.BodyParts.OfType<MimePart>()
                         .Where(p => !p.IsAttachment && !string.IsNullOrEmpty(p.ContentId) && p is not TextPart))
            {
                body.LinkedResources.Add(part);
            }
        }
        CopyAttachments(original, body);
        message.Body = body.ToMessageBody();
        return message;
    }

    /// <summary>Abbestell-Mail. Kam der Newsletter an eine Plus-Adresse, geht sie auch von dieser aus.</summary>
    public static MimeMessage BuildUnsubscribe(SourceAccount account, UnsubscribeMail target, IEnumerable<string> receivedAt)
    {
        var message = NewMessage(account);
        message.To.Add(MailboxAddress.Parse(target.Address));
        message.Subject = OneLine(target.Subject);
        message.Body = new TextPart("plain") { Text = target.Body.Length > 0 ? target.Body : "unsubscribe" };

        var own = message.From.Mailboxes.First();
        if (receivedAt.FirstOrDefault(a => IsAddress(a) && WithoutTag(a) == own.Address.ToLowerInvariant()
                && !a.Equals(own.Address, StringComparison.OrdinalIgnoreCase)) is { } plus)
        {
            // Als Absender gegenüber dem Mailserver bleibt die eigentliche Adresse stehen.
            message.Sender = own;
            message.From.Clear();
            message.From.Add(new MailboxAddress(own.Name, plus));
        }
        return message;
    }

    private static string WithoutTag(string address)
    {
        var at = address.LastIndexOf('@');
        return (address[..at].Split('+')[0] + address[at..]).ToLowerInvariant();
    }

    /// <summary>Prüft eine einzelne Adresse („name@host.tld“).</summary>
    public static bool IsAddress(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.IndexOfAny(['\r', '\n', ',', ';', '<', '>', ' ']) < 0
        && MailboxAddress.TryParse(value, out var a)
        && a.Address.IndexOf('@') is > 0 and var at
        && a.Address[(at + 1)..].Contains('.')
        && string.Equals(a.Address, value, StringComparison.OrdinalIgnoreCase);

    /// <summary>Liest eine Empfängerliste. False, wenn ein Eintrag keine gültige Adresse ist.</summary>
    public static bool TryParseList(string? value, out InternetAddressList list)
    {
        list = [];
        if (string.IsNullOrWhiteSpace(value)) return true;
        return InternetAddressList.TryParse(value.Replace(';', ',').Trim().TrimEnd(','), out list!)
            && list.Mailboxes.All(m => IsAddress(m.Address));
    }

    private static MimeMessage NewMessage(SourceAccount account)
    {
        var creds = ImapCredentials.Parse(account.CredentialsJson);
        var message = new MimeMessage { Date = DateTimeOffset.Now };
        message.From.Add(new MailboxAddress(
            string.IsNullOrWhiteSpace(creds.FromName) ? "" : creds.FromName, creds.EffectiveFromAddress));
        var at = creds.EffectiveFromAddress.LastIndexOf('@');
        message.MessageId = at > 0
            ? MimeUtils.GenerateMessageId(creds.EffectiveFromAddress[(at + 1)..])
            : MimeUtils.GenerateMessageId();
        return message;
    }

    private static void AddAll(InternetAddressList target, string? value)
    {
        if (!TryParseList(value, out var parsed)) throw new ArgumentException($"Ungültige Empfängeradresse: {value}");
        target.AddRange(parsed);
    }

    private static void CopyAttachments(MimeMessage original, BodyBuilder body)
    {
        foreach (var attachment in original.Attachments) body.Attachments.Add(attachment);
    }

    private static ContentType ParseType(string? type) =>
        ContentType.TryParse(type ?? "", out var parsed) ? parsed : new ContentType("application", "octet-stream");

    private static string OneLine(string? s) => (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
}
