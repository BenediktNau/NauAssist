using NauAssist.Backend.Features.Mail.Client;

namespace NauAssist.Backend.Features.Mail.Rules;

/// <summary>Reine Auswertung von Mail-Regeln — ohne DB und IMAP.</summary>
public static class MailRuleMatcher
{
    private static readonly HashSet<string> TrashNames = new(StringComparer.OrdinalIgnoreCase)
    {
        MailFolders.Trash, "papierkorb", "deleted items", "deleted messages", "gelöschte elemente",
    };

    /// <summary>Systemordner, in die eine Regel nicht verschieben darf (sinnlos oder irreführend).</summary>
    private static readonly HashSet<string> SystemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        MailFolders.Inbox, MailFolders.Sent, "gesendet", "sent items", "sent messages", "gesendete elemente",
        "drafts", "entwürfe",
    };

    public static bool Matches(MailRuleConditions c, MailMessage mail)
    {
        if (c.IsEmpty) return false;
        var from = mail.FromAddress.Trim();

        if (!string.IsNullOrWhiteSpace(c.FromAddress)
            && !string.Equals(from, c.FromAddress.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(c.FromDomain))
        {
            var domain = NormalizeDomain(c.FromDomain);
            var at = from.LastIndexOf('@');
            var mailDomain = at >= 0 ? from[(at + 1)..].ToLowerInvariant() : "";
            if (mailDomain != domain && !mailDomain.EndsWith("." + domain, StringComparison.Ordinal)) return false;
        }

        if (!string.IsNullOrWhiteSpace(c.ToContains)
            && !mail.ToAddresses.Contains(c.ToContains.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(c.SubjectContains)
            && !mail.Subject.Contains(c.SubjectContains.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Wertet alle Regeln für eine Mail aus. Stichtag ist <c>max(EffectiveFrom, accountCreatedAt)</c>;
    /// <paramref name="ignoreEffectiveFrom"/> (ausdrücklich gewünschtes Aufräumen) hebt beide auf.
    /// </summary>
    public static MailRuleOutcome Evaluate(
        IReadOnlyList<MailRule> rules,
        MailMessage mail,
        DateTimeOffset accountCreatedAt,
        bool ignoreEffectiveFrom = false)
    {
        if (!ignoreEffectiveFrom && mail.ReceivedAt < accountCreatedAt) return new MailRuleOutcome(null, false, null, []);

        var matched = rules
            .Where(r => r.Enabled)
            .Where(r => r.AccountId is null || r.AccountId == mail.AccountId)
            .Where(r => ignoreEffectiveFrom || mail.ReceivedAt >= r.EffectiveFrom)
            .OrderBy(r => r.Priority)
            .ThenBy(r => r.Id)
            .Where(r => Matches(r.Conditions, mail))
            .ToList();

        return new MailRuleOutcome(
            matched.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.Actions.MoveToFolder)),
            matched.Any(r => r.Actions.MarkSeen),
            matched.Select(r => r.Actions.SetImportance).FirstOrDefault(i => i is not null),
            matched);
    }

    /// <summary>Stabiler Schlüssel einer Mail über UID-Wechsel hinweg.</summary>
    public static string MailKey(MailMessage mail) =>
        !string.IsNullOrWhiteSpace(mail.MessageId)
            ? mail.MessageId
            : $"{mail.FromAddress.Trim().ToLowerInvariant()}|{mail.Subject}|{mail.ReceivedAt:O}";

    public static string NormalizeDomain(string input)
    {
        var d = input.Trim().ToLowerInvariant();
        if (d.StartsWith("*@", StringComparison.Ordinal)) d = d[2..];
        else if (d.StartsWith('@')) d = d[1..];
        return d.Trim();
    }

    public static MailRuleValidation Validate(MailRuleConditions c, MailRuleActions a)
    {
        if (!string.IsNullOrWhiteSpace(c.FromDomain) && NormalizeDomain(c.FromDomain).Length == 0)
        {
            return MailRuleValidation.Fail("from_domain ist leer — z.B. 'linkedin.com' angeben.");
        }
        if (c.IsEmpty) return MailRuleValidation.Fail("Mindestens eine Bedingung angeben (Absender, Domain, Empfänger oder Betreff).");
        if (a.IsEmpty) return MailRuleValidation.Fail("Mindestens eine Aktion angeben (move_to_folder, mark_seen, set_importance oder forward_to).");
        if (!string.IsNullOrWhiteSpace(a.ForwardTo) && !MailComposer.IsAddress(a.ForwardTo.Trim()))
        {
            return MailRuleValidation.Fail("Die Weiterleitungs-Adresse ist keine gültige E-Mail-Adresse.");
        }
        if (!string.IsNullOrWhiteSpace(a.MoveToFolder) && TrashNames.Contains(a.MoveToFolder.Trim()))
        {
            return MailRuleValidation.Fail("Regeln dürfen nicht in den Papierkorb verschieben — Löschen läuft über propose_mail_deletion.");
        }
        if (!string.IsNullOrWhiteSpace(a.MoveToFolder) && SystemNames.Contains(a.MoveToFolder.Trim()))
        {
            return MailRuleValidation.Fail("Posteingang, Gesendet und Entwürfe sind als Ziel nicht erlaubt — für 'wichtig markieren' set_importance verwenden.");
        }
        return MailRuleValidation.Valid;
    }
}
