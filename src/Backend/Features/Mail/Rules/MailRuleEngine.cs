using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;
using NauAssist.Backend.Features.Mail.Client;

namespace NauAssist.Backend.Features.Mail.Rules;

public sealed record MailRuleRunResult(int Applied, int Errors, IReadOnlyList<string> Examples)
{
    public static readonly MailRuleRunResult Empty = new(0, 0, []);
}

/// <summary>
/// Führt Mail-Regeln aus: im Takt für neu gespiegelte Posteingangs-Mails (vor der Einstufung) und
/// auf Wunsch einmalig für den ganzen gespiegelten Posteingang. Jede Regel bearbeitet eine Mail
/// höchstens einmal (Protokoll über den Mail-Schlüssel) — zurückgeholte Mails bleiben, wo sie sind.
///
/// Weitergeleitet wird nur im Takt (nie rückwirkend) und nur bei Regeln, deren Weiterleitung der
/// Nutzer selbst bestätigt hat.
/// </summary>
public sealed class MailRuleEngine
{
    private const int MaxPerTick = 500;
    private const int MaxExamples = 5;

    /// <summary>Notbremse: höchstens so viele Weiterleitungen je Durchlauf, der Rest folgt im nächsten.</summary>
    internal const int MaxForwardsPerRun = 50;

    /// <summary>Kennzeichnet im Protokoll bereits weitergeleitete Mails (auch wenn Folgeaktionen scheitern).</summary>
    private const string ForwardKeyPrefix = "fwd:";

    private readonly SourceAccountRepository _accounts;
    private readonly IMailGateway _gateway;
    private readonly MailRepository _mails;
    private readonly MailRuleRepository _rules;
    private readonly IMailClientGateway _client;
    private readonly IMailSender _sender;
    private readonly ILogger<MailRuleEngine> _logger;

    public MailRuleEngine(
        SourceAccountRepository accounts,
        IMailGateway gateway,
        MailRepository mails,
        MailRuleRepository rules,
        IMailClientGateway client,
        IMailSender sender,
        ILogger<MailRuleEngine> logger)
    {
        _client = client;
        _sender = sender;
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
        var keys = mails.Select(MailRuleMatcher.MailKey).ToList();
        var handled = await _rules.HandledKeysAsync([.. keys, .. keys.Select(k => ForwardKeyPrefix + k)], ct);
        var forwards = 0;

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

            var forwarding = tick
                ? outcome.Matched
                    .Where(r => r.ForwardActive && !handled.Contains((r.Id, mail.AccountId, ForwardKeyPrefix + key)))
                    .ToList()
                : [];
            if (forwarding.Count > 0 && forwards + forwarding.Count > MaxForwardsPerRun) continue; // nächster Durchlauf

            try
            {
                foreach (var rule in forwarding)
                {
                    forwards++;
                    await ForwardAsync(account, mail, rule, key, now, ct);
                }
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

    /// <summary>
    /// Leitet eine Mail weiter und protokolliert das sofort: scheitert danach eine andere Aktion, wird
    /// beim nächsten Versuch nicht noch einmal weitergeleitet.
    /// </summary>
    private async Task ForwardAsync(
        SourceAccount account, MailMessage mail, MailRule rule, string key,
        DateTimeOffset now, CancellationToken ct)
    {
        var to = rule.Actions.ForwardTo!;
        var original = await _client.LoadRawAsync(account, mail.Folder, mail.Uid, ct)
            ?? throw new ArgumentException("Die Mail wurde zum Weiterleiten nicht gefunden.");
        // Unter der UID muss noch dieselbe Mail liegen.
        if (mail.MessageId is not null
            && !string.Equals(ImapMailGateway.NormalizeId(original.MessageId), mail.MessageId, StringComparison.Ordinal))
        {
            throw new MailPolicyException("Unter der UID liegt inzwischen eine andere Mail.");
        }

        // Schleifen: schon von einer Regel weitergeleitet, zurück an den Absender oder ins selbe Postfach.
        var self = ImapCredentials.Parse(account.CredentialsJson).EffectiveFromAddress;
        var loop = original.Headers.Contains(MailComposer.ForwardedHeader)
            || string.Equals(to, mail.FromAddress, StringComparison.OrdinalIgnoreCase)
            || string.Equals(to, self, StringComparison.OrdinalIgnoreCase);
        string note;
        if (loop)
        {
            note = $"nicht weitergeleitet an {to} (würde eine Schleife ergeben)";
        }
        else
        {
            await _sender.SendAsync(account, MailComposer.BuildRuleForward(account, original, to, rule.Name), ct);
            note = $"weitergeleitet an {to}";
        }

        await _rules.AddLogAsync(new MailRuleLogEntry(
            rule.Id, rule.Name, account.Id, ForwardKeyPrefix + key, mail.MessageId, mail.Subject, mail.FromAddress,
            note, mail.Folder, null, now), CancellationToken.None);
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
        if (parts.Count == 0 && !string.IsNullOrWhiteSpace(rule.Actions.ForwardTo))
        {
            return rule.ForwardActive ? "Weiterleitung geprüft" : "Weiterleitung noch nicht bestätigt";
        }
        return parts.Count == 0 ? "keine Aktion (von früherer Regel überlagert)" : string.Join("; ", parts);
    }
}
