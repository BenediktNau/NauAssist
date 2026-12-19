using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;
using NauAssist.Backend.Features.Mail.Rules;

namespace NauAssist.Backend.Features.Mail;

public sealed record MailAssistantResult(int NewMails, int Triaged, int RepliesDetected, int Nudged, int Errors, int RulesApplied = 0);

/// <summary>
/// Ein Durchlauf des Mail-Assistenten für den aktuellen User:
/// Postfächer abgleichen → Antworten erkennen → Mail-Regeln → neue Mails einstufen → Hinweise senden.
/// Wird vom <c>AutonomousAgentScheduler</c> pro Tick aufgerufen.
/// </summary>
public sealed class MailAssistant
{
    private readonly SourceAccountRepository _accounts;
    private readonly IMailGateway _gateway;
    private readonly MailRepository _mails;
    private readonly MailRuleEngine _ruleEngine;
    private readonly MailTriageClassifier _classifier;
    private readonly UnansweredMailNudger _nudger;
    private readonly MailOptions _options;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ILogger<MailAssistant> _logger;

    public MailAssistant(
        SourceAccountRepository accounts,
        IMailGateway gateway,
        MailRepository mails,
        MailRuleEngine ruleEngine,
        MailTriageClassifier classifier,
        UnansweredMailNudger nudger,
        IOptions<MailOptions> options,
        Func<DateTimeOffset> clock,
        ILogger<MailAssistant> logger)
    {
        _accounts = accounts;
        _gateway = gateway;
        _mails = mails;
        _ruleEngine = ruleEngine;
        _classifier = classifier;
        _nudger = nudger;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    public async Task<MailAssistantResult> RunAsync(CancellationToken ct)
    {
        var now = _clock();
        var since = now.AddDays(-_options.LookbackDays);
        var newMails = 0;
        var replies = 0;
        var errors = 0;

        var accounts = await _accounts.ListEnabledAsync(ImapObserver.SourceKey, ct);
        foreach (var account in accounts)
        {
            try
            {
                var fetched = await _gateway.FetchRecentAsync(account, since, ct);
                newMails += await _mails.SyncAsync(account.Id, MailDirection.In, fetched.Inbox, now, ct);
                await _mails.SyncAsync(account.Id, MailDirection.Out, fetched.Sent, now, ct);
                replies += await _mails.DetectRepliesAsync(account.Id, now, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                errors++;
                _logger.LogWarning(ex, "Mail-Abgleich für Account {Id} ({Name}) fehlgeschlagen.", account.Id, account.DisplayName);
            }
        }

        // Regeln vor der Einstufung: verschobene Mails kosten keinen LLM-Aufruf mehr.
        var rulesApplied = 0;
        try
        {
            var rules = await _ruleEngine.RunAsync(_clock(), ct);
            rulesApplied = rules.Applied;
            errors += rules.Errors;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            errors++;
            _logger.LogWarning(ex, "Mail-Regeln konnten nicht ausgeführt werden.");
        }

        var triaged = await TriageAsync(now, ct);

        var nudged = 0;
        try
        {
            // Frische Uhrzeit: Abgleich und Einstufung können das Hinweis-Fenster überschritten haben.
            nudged = await _nudger.RunAsync(_clock(), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            errors++;
            _logger.LogWarning(ex, "Mail-Hinweise konnten nicht verschickt werden.");
        }

        return new MailAssistantResult(newMails, triaged, replies, nudged, errors, rulesApplied);
    }

    private async Task<int> TriageAsync(DateTimeOffset now, CancellationToken ct)
    {
        // Großzügig laden: Automails und bereits beantwortete Mails kosten keinen LLM-Aufruf.
        var pending = await _mails.ListPendingTriageAsync(_options.MaxTriagePerTick * 8, ct);
        var triaged = 0;
        var llmCalls = 0;

        foreach (var mail in pending)
        {
            if (mail.Automated)
            {
                await _mails.SetTriageAsync(mail.Id, MailImportance.Low, false, "Automatische Mail/Newsletter", now, ct);
                triaged++;
                continue;
            }
            if (mail.RepliedAt is not null)
            {
                await _mails.SetTriageAsync(mail.Id, MailImportance.Normal, false, "Bereits beantwortet", now, ct);
                triaged++;
                continue;
            }
            if (llmCalls >= _options.MaxTriagePerTick) continue;

            llmCalls++;
            try
            {
                var result = await _classifier.ClassifyAsync(mail, ct);
                if (result is null) continue; // bleibt offen, nächster Tick versucht es erneut
                await _mails.SetTriageAsync(mail.Id, result.Importance, result.NeedsReply, result.Reason, now, ct);
                triaged++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Mail {Id} konnte nicht eingestuft werden.", mail.Id);
            }
        }

        return triaged;
    }
}
