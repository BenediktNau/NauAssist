using MimeKit;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;
using NauAssist.Backend.Features.Mail.Client;
using NauAssist.Backend.Features.Web;

namespace NauAssist.Backend.Features.Mail.Newsletters;

/// <summary>Ein Absender in der Übersicht. Folder/Uid zeigen auf seine neueste Mail mit Abbestell-Angabe.</summary>
/// <param name="Read">Wie viele der <paramref name="Count"/> Mails gelesen sind.</param>
/// <param name="Selected">In der Auswahl schon angehakt, weil der Nutzer den Absender genannt hat.</param>
public sealed record NewsletterSender(
    long AccountId, string Folder, uint UidValidity, uint Uid, string Address, string Name,
    int Count, int Read, DateTimeOffset LastAt, string Method, string? Url, bool Suspicious, bool Selected);

/// <param name="FailedAccounts">Postfächer, die gerade nicht erreichbar sind.</param>
public sealed record NewsletterOverview(IReadOnlyList<NewsletterSender> Senders, IReadOnlyList<string> FailedAccounts);

/// <param name="Status"><c>done</c> (abbestellt), <c>mailed</c> (Abbestell-Mail verschickt), <c>page</c> (Nutzer macht es auf der Seite) oder <c>failed</c>.</param>
/// <param name="Url">Seite zum Abbestellen im Browser, falls es eine gibt.</param>
public sealed record UnsubscribeResult(string Status, string? Url);

/// <param name="Complete">false: Unterwegs ging etwas schief, der Rest liegt noch am alten Ort.</param>
public sealed record TrashResult(IReadOnlyList<MovedMails> Moved, bool Complete);

public sealed record MovedMails(string Folder, string TargetFolder, IReadOnlyList<uint> From, IReadOnlyList<uint> To);

/// <summary>
/// Newsletter finden und abbestellen. <see cref="UnsubscribeAsync"/> und <see cref="TrashAsync"/> gehören
/// hinter einen Klick des Nutzers; der Agent darf nur <see cref="ListAsync"/>.
/// </summary>
public sealed class NewsletterService
{
    public const string HttpClientName = "newsletter-unsubscribe";

    /// <summary>Zeitraum der Übersicht.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(180);

    private const int MaxMoveBatch = 500;

    private readonly SourceAccountRepository _accounts;
    private readonly IMailClientGateway _gateway;
    private readonly IMailSender _sender;
    private readonly MailRepository _mirror;
    private readonly UnsubscribedSenders _unsubscribed;
    private readonly IHttpClientFactory _http;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ILogger<NewsletterService> _logger;

    public NewsletterService(
        SourceAccountRepository accounts,
        IMailClientGateway gateway,
        IMailSender sender,
        MailRepository mirror,
        UnsubscribedSenders unsubscribed,
        IHttpClientFactory http,
        Func<DateTimeOffset> clock,
        ILogger<NewsletterService> logger)
    {
        _accounts = accounts;
        _gateway = gateway;
        _sender = sender;
        _mirror = mirror;
        _unsubscribed = unsubscribed;
        _http = http;
        _clock = clock;
        _logger = logger;
    }

    /// <param name="senders">Namen oder Adressen; leer = alle Newsletter.</param>
    public async Task<NewsletterOverview> ListAsync(
        IReadOnlyList<string> senders, bool neverRead, long? accountId, CancellationToken ct)
    {
        var done = await _unsubscribed.ListAsync(ct);
        var result = new List<NewsletterSender>();
        var failed = new List<string>();
        foreach (var account in await _accounts.ListEnabledAsync(ImapObserver.SourceKey, ct))
        {
            if (accountId is not null && account.Id != accountId) continue;
            try
            {
                var mails = await _gateway.NewslettersAsync(account, senders, _clock() - Window, ct);
                result.AddRange(mails
                    .GroupBy(m => m.FromAddress, StringComparer.OrdinalIgnoreCase)
                    .Select(g => ToSender(account.Id, g.ToList(), selectable: senders.Count > 0))
                    // Schon abbestellt und seither still: nicht noch einmal anbieten.
                    .Where(s => !done.Any(d => d.Matches(account.Id, s.Address) && !d.IgnoredBy(s.LastAt))));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Newsletter in Postfach {Id} konnten nicht gelesen werden.", account.Id);
                failed.Add(account.DisplayName);
            }
        }
        return new NewsletterOverview(
            result.Where(s => !neverRead || s.Read == 0).OrderByDescending(s => s.Count).ThenBy(s => s.Name).ToList(), failed);
    }

    public async Task<UnsubscribeResult> UnsubscribeAsync(
        SourceAccount account, string folder, uint uid, uint uidValidity, bool despiteWarning, CancellationToken ct)
    {
        var mail = await _gateway.OpenAsync(account, folder, uid, ct);
        if (mail is null || mail.Entry.UidValidity != uidValidity)
        {
            throw new MailPolicyException("Diese Mail liegt nicht mehr dort. Bitte lade die Liste neu.");
        }
        var info = mail.Unsubscribe ?? UnsubscribeInfo.None;
        if (info.Method == UnsubscribeMethods.None) throw new MailPolicyException("Dieser Absender bietet kein Abbestellen an.");
        if (info.Suspicious && !despiteWarning)
        {
            throw new MailPolicyException("Der Absender wirkt verdächtig. Abbestellen würde ihm zeigen, dass deine Adresse aktiv ist.");
        }

        var result = await RunAsync(account, mail, info, ct);
        if (result.Status != "failed")
        {
            var e = mail.Entry;
            await _unsubscribed.AddAsync(new UnsubscribedSender(
                account.Id, e.FromAddress, e.FromName.Length > 0 ? e.FromName : e.FromAddress, info.Method, _clock()), CancellationToken.None);
        }
        return result;
    }

    private async Task<UnsubscribeResult> RunAsync(SourceAccount account, MailFull mail, UnsubscribeInfo info, CancellationToken ct)
    {
        var page = info.Page?.AbsoluteUri;
        if (info.OneClick is not null)
        {
            if (await PostAsync(info.OneClick, ct)) return new UnsubscribeResult("done", null);
            if (info.Mail is null) return new UnsubscribeResult("failed", page);
        }
        if (info.Mail is null) return new UnsubscribeResult("page", page);

        var message = MailComposer.BuildUnsubscribe(account, info.Mail, mail.To.Concat(mail.Cc).Select(p => p.Address));
        await _sender.SendAsync(account, message, ct);
        if (!MailDispatcher.SavesSentItself(account))
        {
            try
            {
                await _gateway.AppendSentAsync(account, message, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Kopie der Abbestell-Mail konnte nicht abgelegt werden.");
            }
        }
        return new UnsubscribeResult("mailed", null);
    }

    private async Task<bool> PostAsync(Uri target, CancellationToken ct)
    {
        try
        {
            if (!SsrfGuard.IsAllowedUrl(target.AbsoluteUri, out _)) return false;
            using var request = new HttpRequestMessage(HttpMethod.Post, target)
            {
                Content = new FormUrlEncodedContent([new("List-Unsubscribe", "One-Click")]),
            };
            using var response = await _http.CreateClient(HttpClientName)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.IsSuccessStatusCode) return true;
            _logger.LogInformation("Abbestellen bei {Host}: HTTP {Status}.", target.Host, (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            _logger.LogInformation(ex, "Abbestellen bei {Host} fehlgeschlagen.", target.Host);
        }
        return false;
    }

    /// <summary>
    /// Alle Newsletter-Mails genau dieser Absender. Bestellbestätigungen und andere Mails ohne
    /// Abbestell-Angabe sowie markierte Mails gehören nicht dazu.
    /// </summary>
    public async Task<IReadOnlyList<NewsletterMail>> OldMailsAsync(
        SourceAccount account, IReadOnlyList<string> addresses, CancellationToken ct)
    {
        var wanted = addresses.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (await _gateway.NewslettersAsync(account, addresses, null, ct))
            .Where(m => wanted.Contains(m.FromAddress) && !m.Flagged && m.Unsubscribe.Method != UnsubscribeMethods.None)
            .ToList();
    }

    public async Task<TrashResult> TrashAsync(
        SourceAccount account, IReadOnlyList<string> addresses, CancellationToken ct)
    {
        var moved = new List<MovedMails>();
        var mails = await OldMailsAsync(account, addresses, ct);
        try
        {
            foreach (var group in mails.GroupBy(m => (m.Folder, m.UidValidity)))
            {
                foreach (var chunk in group.Select(m => m.Uid).Chunk(MaxMoveBatch))
                {
                    var move = await _gateway.MoveAsync(account, group.Key.Folder, chunk, group.Key.UidValidity, MailFolders.Trash, ct);
                    moved.Add(new MovedMails(group.Key.Folder, move.TargetFolder, chunk, move.Uids));
                    foreach (var uid in chunk) await _mirror.RemoveAsync(account.Id, group.Key.Folder, uid, CancellationToken.None);
                }
            }
        }
        catch (Exception ex) when (moved.Count > 0)
        {
            // Was schon verschoben ist, muss der Nutzer zurückholen können.
            _logger.LogWarning(ex, "Alte Newsletter in Postfach {Id} nur teilweise verschoben.", account.Id);
            return new TrashResult(moved, Complete: false);
        }
        return new TrashResult(moved, Complete: true);
    }

    private static NewsletterSender ToSender(long accountId, List<NewsletterMail> all, bool selectable)
    {
        // Gmail zeigt dieselbe Mail unter jedem Label.
        var mails = all.DistinctBy(m => m.MessageId ?? $"{m.Folder}|{m.Uid}").OrderByDescending(m => m.ReceivedAt).ToList();
        // Eine unverdächtige Mail geht vor: Eine gefälschte oder falsch einsortierte soll den echten Absender nicht verdächtig machen.
        var offers = mails.Where(m => m.Unsubscribe.Method != UnsubscribeMethods.None).ToList();
        var latest = offers.FirstOrDefault(m => !m.Unsubscribe.Suspicious) ?? offers.FirstOrDefault() ?? mails[0];
        var info = latest.Unsubscribe;
        return new NewsletterSender(
            accountId, latest.Folder, latest.UidValidity, latest.Uid, latest.FromAddress,
            string.IsNullOrWhiteSpace(latest.FromName) ? latest.FromAddress : latest.FromName,
            mails.Count, mails.Count(m => m.Seen), mails[0].ReceivedAt,
            info.Method, info.Method == UnsubscribeMethods.Web ? info.Page?.AbsoluteUri : null, info.Suspicious,
            Selected: selectable && !info.Suspicious && info.Method is (UnsubscribeMethods.OneClick or UnsubscribeMethods.Mail));
    }
}
