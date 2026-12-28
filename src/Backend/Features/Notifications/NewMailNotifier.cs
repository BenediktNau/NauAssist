using System.Globalization;
using Microsoft.Extensions.Caching.Memory;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;
using NauAssist.Backend.Features.Mail;
using NauAssist.Backend.Features.Mail.Client;
using NauAssist.Backend.Features.Mail.Rules;
using NauAssist.Backend.Features.WatchJobs.Notify;

namespace NauAssist.Backend.Features.Notifications;

/// <summary>
/// Meldet neue Mails im Posteingang. Merkt sich je Postfach die letzte gesehene UID, damit jede Mail
/// höchstens einmal gemeldet wird. Mails, die eine Regel ohnehin wegsortiert, bleiben still.
/// </summary>
public sealed class NewMailNotifier
{
    internal const string CursorSource = "mail-notify";

    /// <summary>Mehr auf einmal werden zu einer Meldung zusammengefasst.</summary>
    private const int MaxSingle = 3;

    /// <summary>Nach einer Pause (Server aus, Push gerade erst aktiviert) keine alten Mails nachmelden.</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(2);

    /// <summary>Nicht jede Minute neu anmelden, sonst sperrt der Mailserver womöglich das Konto.</summary>
    private static readonly TimeSpan RetryAfterError = TimeSpan.FromMinutes(15);

    private readonly SourceAccountRepository _accounts;
    private readonly SourceCursorRepository _cursors;
    private readonly IMailClientGateway _gateway;
    private readonly MailRuleRepository _rules;
    private readonly UserNotifier _notifier;
    private readonly IMemoryCache _cache;
    private readonly ILogger<NewMailNotifier> _logger;

    public NewMailNotifier(
        SourceAccountRepository accounts,
        SourceCursorRepository cursors,
        IMailClientGateway gateway,
        MailRuleRepository rules,
        UserNotifier notifier,
        IMemoryCache cache,
        ILogger<NewMailNotifier> logger)
    {
        _accounts = accounts;
        _cursors = cursors;
        _gateway = gateway;
        _rules = rules;
        _notifier = notifier;
        _cache = cache;
        _logger = logger;
    }

    public async Task RunAsync(NotificationPreferences preferences, DateTimeOffset now, CancellationToken ct)
    {
        if (preferences.Mail == NotificationPreferences.MailOff) return;

        foreach (var account in await _accounts.ListEnabledAsync(ImapObserver.SourceKey, ct))
        {
            // Mit dem Änderungsdatum: neue Zugangsdaten gelten sofort.
            var errorKey = $"mail-notify-error:{account.Id}:{account.UpdatedAt.UtcTicks}";
            if (_cache.TryGetValue(errorKey, out _)) continue;
            try
            {
                await CheckAsync(account, preferences, now, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _cache.Set(errorKey, true, RetryAfterError);
                _logger.LogWarning(ex, "Neue Mails in Postfach {Id} konnten nicht geprüft werden.", account.Id);
            }
        }
    }

    private async Task CheckAsync(
        SourceAccount account, NotificationPreferences preferences, DateTimeOffset now, CancellationToken ct)
    {
        var since = Parse(await _cursors.GetAsync(CursorSource, account.Id, ct));
        var news = await _gateway.InboxNewsAsync(account, since, ct);
        if (news.Mark == since) return;

        // Erst merken, dann melden: lieber eine Meldung verlieren als doppelt klingeln.
        await _cursors.SetAsync(CursorSource, account.Id, FormattableString.Invariant($"{news.Mark.UidValidity}:{news.Mark.LastUid}"), now, ct);
        if (news.Mails.Count == 0) return;

        var rules = await _rules.ListAsync(ct);
        var mails = news.Mails
            .Where(m => !m.Seen && m.ReceivedAt > now - MaxAge && Wanted(m, account, rules, preferences))
            .OrderBy(m => m.ReceivedAt)
            .ToList();
        if (mails.Count == 0) return;

        if (mails.Count > MaxSingle)
        {
            var senders = mails.Select(Sender).Distinct().ToList();
            await _notifier.SendAsync("mail_new", new WatchNotification(
                $"{mails.Count} neue Mails",
                string.Join(", ", senders.Take(4)) + (senders.Count > 4 ? " …" : ""),
                "/?mail",
                $"mail-{account.Id}"), preferences, ct);
            return;
        }

        foreach (var mail in mails)
        {
            await _notifier.SendAsync("mail_new", new WatchNotification(
                Sender(mail),
                string.IsNullOrWhiteSpace(mail.Subject) ? "(ohne Betreff)" : mail.Subject,
                $"/?mail={Uri.EscapeDataString($"{account.Id}|{mail.Folder}|{mail.Uid}")}",
                $"mail-{account.Id}-{mail.Uid}"), preferences, ct);
        }
    }

    private static bool Wanted(
        MailSummary mail, SourceAccount account, IReadOnlyList<MailRule> rules, NotificationPreferences preferences)
    {
        var outcome = MailRuleMatcher.Evaluate(rules, ToMessage(mail, account.Id), account.CreatedAt);
        if (outcome.MoveRule is not null || outcome.MarkSeen || outcome.Importance == MailImportance.Low) return false;
        return preferences.Mail == NotificationPreferences.MailAll
            || !mail.Automated
            || outcome.Importance == MailImportance.High;
    }

    private static MailMessage ToMessage(MailSummary m, long accountId) => MailRepository.Map(new()
    {
        AccountId = accountId,
        Folder = m.Folder,
        UidValidity = m.UidValidity,
        Uid = m.Uid,
        MessageId = m.MessageId,
        FromAddress = m.FromAddress,
        FromName = m.FromName,
        ToAddresses = m.ToAddresses,
        Subject = m.Subject,
        ReceivedAt = m.ReceivedAt,
        Automated = m.Automated,
    });

    private static string Sender(MailSummary mail) =>
        !string.IsNullOrWhiteSpace(mail.FromName) ? mail.FromName
        : !string.IsNullOrWhiteSpace(mail.FromAddress) ? mail.FromAddress
        : "(unbekannt)";

    private static InboxMark? Parse(string? cursor) =>
        cursor?.Split(':') is [var validity, var last]
        && uint.TryParse(validity, NumberStyles.None, CultureInfo.InvariantCulture, out var v)
        && uint.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out var l)
            ? new InboxMark(v, l)
            : null;
}
