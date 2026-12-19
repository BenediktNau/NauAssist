using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;

namespace NauAssist.Backend.Features.Mail.Rules;

public sealed record MailRuleRunResult(int Applied, int Errors, IReadOnlyList<string> Examples)
{
    public static readonly MailRuleRunResult Empty = new(0, 0, []);
}

/// <summary>
/// Führt Mail-Regeln aus: im Takt für neu gespiegelte Posteingangs-Mails (vor der Einstufung) und
/// auf Wunsch einmalig für den ganzen gespiegelten Posteingang. Jede Regel bearbeitet eine Mail
/// höchstens einmal (Protokoll über den Mail-Schlüssel) — zurückgeholte Mails bleiben, wo sie sind.
/// </summary>
public sealed class MailRuleEngine
{
    private const int MaxPerTick = 500;
    private const int MaxExamples = 5;

    private readonly SourceAccountRepository _accounts;
    private readonly IMailGateway _gateway;
    private readonly MailRepository _mails;
    private readonly MailRuleRepository _rules;
    private readonly ILogger<MailRuleEngine> _logger;

    public MailRuleEngine(
        SourceAccountRepository accounts,
        IMailGateway gateway,
        MailRepository mails,
        MailRuleRepository rules,
        ILogger<MailRuleEngine> logger)
    {
        _accounts = accounts;
        _gateway = gateway;
        _mails = mails;
        _rules = rules;
        _logger = logger;
    }

    public async Task<MailRuleRunResult> RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        var mails = await _rules.ListUncheckedInboxAsync(MaxPerTick, ct);
        if (mails.Count == 0) return MailRuleRunResult.Empty;
        var rules = await _rules.ListAsync(ct);
        return await ProcessAsync(mails, rules, now, ignoreEffectiveFrom: false, tick: true, ct);
    }

    /// <summary>Wendet eine Regel auf alle gespiegelten Posteingangs-Mails an, auch ältere als die Regel.</summary>
    public async Task<MailRuleRunResult> ApplyToExistingAsync(long ruleId, DateTimeOffset now, CancellationToken ct)
    {
        var rule = await _rules.GetAsync(ruleId, ct);
        if (rule is null) return MailRuleRunResult.Empty;
        var mails = await _rules.ListInboxAsync(ct);
        return await ProcessAsync(mails, [rule], now, ignoreEffectiveFrom: true, tick: false, ct);
    }

    private async Task<MailRuleRunResult> ProcessAsync(
        IReadOnlyList<MailMessage> mails,
        IReadOnlyList<MailRule> rules,
        DateTimeOffset now,
        bool ignoreEffectiveFrom,
        bool tick,
        CancellationToken ct)
    {
        var accounts = (await _accounts.ListEnabledAsync(ImapObserver.SourceKey, ct)).ToDictionary(a => a.Id);
        var handled = await _rules.HandledKeysAsync(mails.Select(MailRuleMatcher.MailKey).ToList(), ct);

        var applied = 0;
        var errors = 0;
        var examples = new List<string>();

        foreach (var mail in mails)
        {
            // Mails deaktivierter Konten bleiben ungeprüft, bis das Konto wieder aktiv ist.
            if (!accounts.TryGetValue(mail.AccountId, out var account)) continue;

            var key = MailRuleMatcher.MailKey(mail);
            var applicable = rules.Where(r => !handled.Contains((r.Id, mail.AccountId, key))).ToList();
            var outcome = MailRuleMatcher.Evaluate(applicable, mail, account.CreatedAt, ignoreEffectiveFrom);

            if (outcome.IsEmpty)
            {
                if (tick) await _rules.MarkCheckedAsync(mail.Id, now, ct);
                continue;
            }

            try
            {
                var target = await ApplyAsync(account, mail, outcome, now, ct);
                foreach (var rule in outcome.Matched)
                {
                    await _rules.AddLogAsync(new MailRuleLogEntry(
                        rule.Id, rule.Name, account.Id, key, mail.MessageId, mail.Subject, mail.FromAddress,
                        Describe(rule, outcome, target), mail.Folder, rule == outcome.MoveRule ? target : null, now), ct);
                }
                if (tick && target is null) await _rules.MarkCheckedAsync(mail.Id, now, ct);

                applied++;
                if (examples.Count < MaxExamples)
                {
                    examples.Add($"{mail.Subject} → {target ?? Describe(outcome.Matched[0], outcome, null)}");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                errors++;
                _logger.LogWarning(ex, "Mail-Regeln für Mail {Id} konnten nicht angewendet werden.", mail.Id);
                if (tick) await _rules.RecordFailureAsync(mail.Id, now, ct);
            }
        }

        return new MailRuleRunResult(applied, errors, examples);
    }

    /// <summary>Führt die Aktionen aus; liefert den Zielordner, falls verschoben wurde.</summary>
    private async Task<string?> ApplyAsync(
        SourceAccount account, MailMessage mail, MailRuleOutcome outcome, DateTimeOffset now, CancellationToken ct)
    {
        if (outcome.MarkSeen && !mail.Seen)
        {
            await _gateway.SetSeenAsync(account, mail.Folder, mail.Uid, true, ct);
        }

        if (outcome.MoveRule is { } moveRule)
        {
            var moved = await _gateway.MoveAsync(
                account,
                mail.Folder,
                mail.Uid,
                moveRule.Actions.MoveToFolder!,
                createTargetIfMissing: true,
                allowTrashTarget: false,
                ct,
                new MailIdentity(mail.UidValidity, mail.MessageId));
            await _mails.RemoveAsync(account.Id, mail.Folder, mail.Uid, ct);
            return moved.TargetFolder;
        }

        if (outcome.Importance == MailImportance.Low)
        {
            var reason = $"Regel: {outcome.Matched.First(r => r.Actions.SetImportance is not null).Name}";
            await _mails.SetTriageAsync(mail.Id, MailImportance.Low, needsReply: false, reason, now, ct);
        }
        else if (outcome.Importance is { } importance)
        {
            await _rules.SetRuleImportanceAsync(mail.Id, importance, ct);
        }

        return null;
    }

    private static string Describe(MailRule rule, MailRuleOutcome outcome, string? target)
    {
        var parts = new List<string>();
        if (rule == outcome.MoveRule && target is not null) parts.Add($"verschoben nach {target}");
        if (rule.Actions.MarkSeen) parts.Add("gelesen");
        if (rule.Actions.SetImportance is { } i) parts.Add($"Wichtigkeit {i.ToWire()}");
        return parts.Count == 0 ? "keine Aktion (von früherer Regel überlagert)" : string.Join("; ", parts);
    }
}
