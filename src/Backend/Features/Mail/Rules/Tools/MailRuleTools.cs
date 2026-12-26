using System.Text.Json;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.Chat;
using NauAssist.Backend.Features.Mail.Tools;

namespace NauAssist.Backend.Features.Mail.Rules.Tools;

/// <summary>
/// Gemeinsame Basis der Regel-Tools. Änderungen laufen direkt — außer der Agent hat in diesem Zug
/// Mailinhalte gesehen oder kein User hat den Zug ausgelöst: dann wird nur ein Vorschlag gespeichert,
/// den <see cref="ConfirmMailRuleProposalTool"/> nach der nächsten User-Nachricht ausführt
/// (Schutz gegen Regeln, die eine präparierte Mail unterschieben will).
/// </summary>
public abstract class MailRuleToolBase : MailToolBase
{
    protected const string Create = "create";
    protected const string Update = "update";
    protected const string Delete = "delete";

    protected static readonly TimeSpan ProposalTtl = TimeSpan.FromHours(24);

    protected const string RuleFieldProperties = """
        "name": { "type": "string", "description": "Kurzer Name der Regel, z.B. 'LinkedIn'." },
        "account_id": { "type": "integer", "description": "Nur für dieses Postfach. Weglassen = alle Postfächer." },
        "from_address": { "type": "string", "description": "Bedingung: exakte Absenderadresse." },
        "from_domain": { "type": "string", "description": "Bedingung: Absender-Domain inkl. Subdomains, z.B. 'linkedin.com'." },
        "to_contains": { "type": "string", "description": "Bedingung: Empfänger enthält diesen Text." },
        "subject_contains": { "type": "string", "description": "Bedingung: Betreff enthält diesen Text." },
        "move_to_folder": { "type": "string", "description": "Aktion: in diesen Ordner verschieben ('archive' oder echter Name; wird angelegt). Papierkorb verboten." },
        "mark_seen": { "type": "boolean", "description": "Aktion: als gelesen markieren." },
        "set_importance": { "type": "string", "enum": ["high", "normal", "low"], "description": "Aktion: Wichtigkeit setzen. 'low' = keine Antwort nötig." },
        "forward_to": { "type": "string", "description": "Aktion: an diese E-Mail-Adresse weiterleiten. Bleibt AUS, bis der User es selbst im Mail-Bereich unter Regeln bestätigt — du kannst das nicht bestätigen." },
        "priority": { "type": "integer", "description": "Reihenfolge, kleiner = früher. Weglassen = ans Ende." },
        "apply_to_existing": { "type": "boolean", "description": "Regel sofort auch auf die Mails im Posteingang der letzten Tage anwenden (vorher den User fragen)." }
        """;

    private static readonly string[] ConditionKeys = ["from_address", "from_domain", "to_contains", "subject_contains"];
    private static readonly string[] ActionKeys = ["move_to_folder", "mark_seen", "set_importance", "forward_to"];

    protected MailRuleToolBase(
        SourceAccountRepository accounts,
        MailRuleRepository rules,
        MailRuleEngine engine,
        ChatTurnContext turn,
        Func<DateTimeOffset> clock) : base(accounts)
    {
        Rules = rules;
        Engine = engine;
        Turn = turn;
        Clock = clock;
    }

    protected MailRuleRepository Rules { get; }
    protected MailRuleEngine Engine { get; }
    protected ChatTurnContext Turn { get; }
    protected Func<DateTimeOffset> Clock { get; }

    private bool MustPropose => Turn.UserMessageAt is null || Turn.UntrustedContentSeen;

    /// <summary>Validiert die Änderung und führt sie aus — oder speichert sie als Vorschlag.</summary>
    protected async Task<object> ProposeOrRunAsync(string kind, long? ruleId, JsonElement args, CancellationToken ct)
    {
        var change = await PrepareAsync(kind, ruleId, args, ct);
        if (!MustPropose) return await ExecuteAsync(change, ct);

        var proposal = await Rules.AddProposalAsync(kind, ruleId, args.GetRawText(), Clock(), ct);
        return new
        {
            ok = true,
            needs_confirmation = true,
            proposal_id = proposal.Id,
            proposal = DescribeChange(change),
            message = "Nur vorgeschlagen, weil in diesem Zug Mailinhalte gelesen wurden. Nenne dem User die Regel " +
                      "und bitte um Freigabe; nach seiner Zustimmung confirm_mail_rule_proposal aufrufen.",
        };
    }

    protected sealed record PreparedChange(
        string Kind,
        long? RuleId,
        string? Name,
        long? AccountId,
        bool ClearAccount,
        int? Priority,
        bool? Enabled,
        MailRuleConditions? Conditions,
        MailRuleActions? Actions,
        bool ApplyToExisting);

    /// <summary>Liest und prüft eine Änderung gegen den aktuellen Stand. Wirft <see cref="ArgumentException"/>.</summary>
    protected async Task<PreparedChange> PrepareAsync(string kind, long? ruleId, JsonElement args, CancellationToken ct)
    {
        if (kind == Delete)
        {
            var rule = await Rules.GetAsync(ruleId!.Value, ct) ?? throw new ArgumentException($"Keine Regel mit rule_id {ruleId}.");
            return new PreparedChange(Delete, rule.Id, rule.Name, null, false, null, null, null, null, false);
        }

        var (accountId, clearAccount) = await ParseAccountAsync(args, ct);
        var priority = OptionalInt(args, "priority");
        var enabled = args.TryGetProperty("enabled", out var en) && en.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? en.GetBoolean()
            : (bool?)null;
        var conditions = HasAny(args, ConditionKeys) ? ParseConditions(args) : null;
        var actions = HasAny(args, ActionKeys) ? ParseActions(args) : null;
        var apply = Flag(args, "apply_to_existing");
        var name = OptionalString(args, "name");

        if (kind == Create)
        {
            if (name is null) throw new ArgumentException("name ist erforderlich.");
            Validate(conditions ?? new(null, null, null, null), actions ?? new(null, false, null));
            return new PreparedChange(Create, null, name, accountId, false, priority, null, conditions, actions, apply);
        }

        var existing = await Rules.GetAsync(ruleId!.Value, ct) ?? throw new ArgumentException($"Keine Regel mit rule_id {ruleId}.");
        // Andere Aktionen zu ersetzen, entfernt eine eingetragene Weiterleitung nicht stillschweigend.
        if (actions is not null && !HasAny(args, ["forward_to"])) actions = actions with { ForwardTo = existing.Actions.ForwardTo };
        Validate(conditions ?? existing.Conditions, actions ?? existing.Actions);
        return new PreparedChange(Update, existing.Id, name, accountId, clearAccount, priority, enabled, conditions, actions, apply);
    }

    protected async Task<object> ExecuteAsync(PreparedChange change, CancellationToken ct)
    {
        var now = Clock();
        switch (change.Kind)
        {
            case Delete:
                if (!await Rules.DeleteAsync(change.RuleId!.Value, ct))
                {
                    throw new ArgumentException($"Keine Regel mit rule_id {change.RuleId}.");
                }
                return new { ok = true, deleted_rule_id = change.RuleId, name = change.Name };

            case Create:
            {
                var rule = await Rules.CreateAsync(
                    change.Name!, change.AccountId, change.Priority, change.Conditions!, change.Actions!, now, ct);
                var applied = change.ApplyToExisting ? await Engine.ApplyToExistingAsync(rule.Id, now, ct) : null;
                return new { ok = true, rule = DescribeRule(rule), applied = DescribeRun(applied), note = ForwardNote(rule) };
            }

            default:
            {
                var rule = await Rules.UpdateAsync(change.RuleId!.Value, new MailRulePatch(
                        change.Name, change.AccountId, change.ClearAccount, change.Priority, change.Enabled,
                        change.Conditions, change.Actions), now, ct)
                    ?? throw new ArgumentException($"Keine Regel mit rule_id {change.RuleId}.");
                var applied = change.ApplyToExisting ? await Engine.ApplyToExistingAsync(rule.Id, now, ct) : null;
                return new { ok = true, rule = DescribeRule(rule), applied = DescribeRun(applied), note = ForwardNote(rule) };
            }
        }
    }

    private static string? ForwardNote(MailRule rule) => rule.ForwardPending
        ? $"Die Weiterleitung an {rule.Actions.ForwardTo} ist noch AUS. Sage dem User, dass er sie selbst im " +
          "Mail-Bereich unter Regeln (oder über das N oben) bestätigen muss."
        : null;

    protected static long RequiredRuleId(JsonElement args, string name = "rule_id") =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var el) && el.TryGetInt64(out var id) && id > 0
            ? id
            : throw new ArgumentException($"{name} ist erforderlich.");

    protected static object DescribeRule(MailRule r) => new
    {
        id = r.Id,
        name = r.Name,
        account_id = r.AccountId,
        priority = r.Priority,
        enabled = r.Enabled,
        conditions = new
        {
            from_address = r.Conditions.FromAddress,
            from_domain = r.Conditions.FromDomain,
            to_contains = r.Conditions.ToContains,
            subject_contains = r.Conditions.SubjectContains,
        },
        actions = new
        {
            move_to_folder = r.Actions.MoveToFolder,
            mark_seen = r.Actions.MarkSeen,
            set_importance = r.Actions.SetImportance?.ToWire(),
            forward_to = r.Actions.ForwardTo,
            forward_confirmed_by_user = r.Actions.ForwardTo is null ? (bool?)null : r.ForwardConfirmedAt is not null,
        },
    };

    private static object? DescribeRun(MailRuleRunResult? r) =>
        r is null ? null : new { applied = r.Applied, errors = r.Errors, examples = r.Examples };

    private static object DescribeChange(PreparedChange c) => new
    {
        kind = c.Kind,
        rule_id = c.RuleId,
        name = c.Name,
        conditions = c.Conditions,
        actions = c.Actions is null ? null : new
        {
            move_to_folder = c.Actions.MoveToFolder,
            mark_seen = c.Actions.MarkSeen,
            set_importance = c.Actions.SetImportance?.ToWire(),
            forward_to = c.Actions.ForwardTo,
        },
        enabled = c.Enabled,
        apply_to_existing = c.ApplyToExisting,
    };

    private static void Validate(MailRuleConditions c, MailRuleActions a)
    {
        var v = MailRuleMatcher.Validate(c, a);
        if (!v.Ok) throw new ArgumentException(v.Error);
    }

    private async Task<(long? AccountId, bool Clear)> ParseAccountAsync(JsonElement args, CancellationToken ct)
    {
        if (!args.TryGetProperty("account_id", out var el)) return (null, false);
        if (el.ValueKind == JsonValueKind.Null || (el.TryGetInt64(out var zero) && zero == 0)) return (null, true);
        if (!el.TryGetInt64(out var id)) throw new ArgumentException("account_id muss eine Zahl sein.");
        var account = await ResolveAccountAsync(id, ct);
        return (account.Id, false);
    }

    private static bool HasAny(JsonElement args, string[] keys) =>
        args.ValueKind == JsonValueKind.Object && keys.Any(k => args.TryGetProperty(k, out _));

    private static MailRuleConditions ParseConditions(JsonElement args) => new(
        OptionalString(args, "from_address"),
        OptionalString(args, "from_domain"),
        OptionalString(args, "to_contains"),
        OptionalString(args, "subject_contains"));

    private static MailRuleActions ParseActions(JsonElement args)
    {
        var importance = OptionalString(args, "set_importance")?.ToLowerInvariant() switch
        {
            null => (MailImportance?)null,
            "high" => MailImportance.High,
            "normal" => MailImportance.Normal,
            "low" => MailImportance.Low,
            var other => throw new ArgumentException($"set_importance '{other}' unbekannt — erlaubt: high, normal, low."),
        };
        return new MailRuleActions(OptionalString(args, "move_to_folder"), Flag(args, "mark_seen"), importance, OptionalString(args, "forward_to"));
    }

    private static int? OptionalInt(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var el) && el.TryGetInt32(out var v) ? v : null;
}

public sealed class ListMailRulesTool : MailRuleToolBase
{
    public ListMailRulesTool(SourceAccountRepository accounts, MailRuleRepository rules, MailRuleEngine engine,
        ChatTurnContext turn, Func<DateTimeOffset> clock) : base(accounts, rules, engine, turn, clock)
    {
    }

    public override string Name => "list_mail_rules";

    public override string Description =>
        "Listet die Mail-Regeln (Bedingungen, Aktionen, Reihenfolge), offene Regel-Vorschläge und optional das " +
        "Protokoll, welche Regel welche Mail bearbeitet hat (für 'warum liegt die Mail in X?').";

    public override JsonElement ParameterSchema { get; } = Schema("""
        {
          "type": "object",
          "properties": {
            "include_log": { "type": "integer", "description": "Anzahl der letzten Protokolleinträge (0–50, Default 0)." }
          }
        }
        """);

    protected override async Task<object> RunAsync(JsonElement args, CancellationToken ct)
    {
        var logCount = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("include_log", out var l)
            && l.TryGetInt32(out var n) ? Math.Clamp(n, 0, 50) : 0;

        var rules = await Rules.ListAsync(ct);
        var proposals = await Rules.ListPendingProposalsAsync(Clock() - ProposalTtl, ct);
        var log = logCount > 0 ? await Rules.ListLogAsync(logCount, ct) : [];

        return new
        {
            ok = true,
            rules = rules.Select(DescribeRule),
            pending_proposals = proposals.Select(p => new
            {
                proposal_id = p.Id,
                kind = p.Kind,
                rule_id = p.RuleId,
                change = JsonDocument.Parse(p.PayloadJson).RootElement,
                created_at = p.CreatedAt.ToString("O"),
            }),
            log = log.Select(e => new
            {
                rule_id = e.RuleId,
                rule = e.RuleName,
                account_id = e.AccountId,
                subject = e.Subject,
                from = e.FromAddress,
                actions = e.Actions,
                from_folder = e.SourceFolder,
                to_folder = e.TargetFolder,
                applied_at = e.AppliedAt.ToString("O"),
            }),
        };
    }
}

public sealed class CreateMailRuleTool : MailRuleToolBase
{
    public CreateMailRuleTool(SourceAccountRepository accounts, MailRuleRepository rules, MailRuleEngine engine,
        ChatTurnContext turn, Func<DateTimeOffset> clock) : base(accounts, rules, engine, turn, clock)
    {
    }

    public override string Name => "create_mail_rule";

    public override string Description =>
        "Legt eine dauerhafte Mail-Regel an: neue Mails, die alle angegebenen Bedingungen erfüllen, werden beim " +
        "Abgleich verschoben/als gelesen markiert/eingestuft/weitergeleitet. Regeln können nie löschen. Eine Weiterleitung " +
        "wird erst aktiv, wenn der User sie selbst in der Oberfläche bestätigt. " +
        "Sage dem User danach kurz, welche Regel du angelegt hast.";

    public override JsonElement ParameterSchema { get; } = Schema($$"""
        {
          "type": "object",
          "properties": { {{RuleFieldProperties}} },
          "required": ["name"]
        }
        """);

    protected override Task<object> RunAsync(JsonElement args, CancellationToken ct) =>
        ProposeOrRunAsync(Create, null, args, ct);
}

public sealed class UpdateMailRuleTool : MailRuleToolBase
{
    public UpdateMailRuleTool(SourceAccountRepository accounts, MailRuleRepository rules, MailRuleEngine engine,
        ChatTurnContext turn, Func<DateTimeOffset> clock) : base(accounts, rules, engine, turn, clock)
    {
    }

    public override string Name => "update_mail_rule";

    public override string Description =>
        "Ändert eine Mail-Regel. Werden Bedingungen übergeben, ersetzen sie ALLE bisherigen Bedingungen; " +
        "ebenso Aktionen. Nicht übergebene Gruppen bleiben. enabled=false pausiert die Regel. " +
        "Ändern sich bei einer Weiterleitung Adresse oder Bedingungen, muss der User sie neu bestätigen.";

    public override JsonElement ParameterSchema { get; } = Schema($$"""
        {
          "type": "object",
          "properties": {
            "rule_id": { "type": "integer", "description": "ID der Regel (aus list_mail_rules)." },
            "enabled": { "type": "boolean", "description": "Regel aktivieren/pausieren." },
            {{RuleFieldProperties}}
          },
          "required": ["rule_id"]
        }
        """);

    protected override Task<object> RunAsync(JsonElement args, CancellationToken ct) =>
        ProposeOrRunAsync(Update, RequiredRuleId(args), args, ct);
}

public sealed class DeleteMailRuleTool : MailRuleToolBase
{
    public DeleteMailRuleTool(SourceAccountRepository accounts, MailRuleRepository rules, MailRuleEngine engine,
        ChatTurnContext turn, Func<DateTimeOffset> clock) : base(accounts, rules, engine, turn, clock)
    {
    }

    public override string Name => "delete_mail_rule";

    public override string Description =>
        "Löscht eine Mail-Regel. Bereits verschobene Mails bleiben, wo sie sind.";

    public override JsonElement ParameterSchema { get; } = Schema("""
        {
          "type": "object",
          "properties": { "rule_id": { "type": "integer", "description": "ID der Regel (aus list_mail_rules)." } },
          "required": ["rule_id"]
        }
        """);

    protected override Task<object> RunAsync(JsonElement args, CancellationToken ct) =>
        ProposeOrRunAsync(Delete, RequiredRuleId(args), args, ct);
}

public sealed class ConfirmMailRuleProposalTool : MailRuleToolBase
{
    public ConfirmMailRuleProposalTool(SourceAccountRepository accounts, MailRuleRepository rules, MailRuleEngine engine,
        ChatTurnContext turn, Func<DateTimeOffset> clock) : base(accounts, rules, engine, turn, clock)
    {
    }

    public override string Name => "confirm_mail_rule_proposal";

    public override string Description =>
        "Führt einen Regel-Vorschlag aus — NUR nachdem der User in einer neuen Nachricht zugestimmt hat.";

    public override JsonElement ParameterSchema { get; } = Schema("""
        {
          "type": "object",
          "properties": { "proposal_id": { "type": "integer", "description": "ID aus der Antwort mit needs_confirmation." } },
          "required": ["proposal_id"]
        }
        """);

    protected override async Task<object> RunAsync(JsonElement args, CancellationToken ct)
    {
        var id = RequiredRuleId(args, "proposal_id");
        var proposal = await Rules.GetPendingProposalAsync(id, ct)
            ?? throw new ArgumentException("Vorschlag nicht gefunden oder schon ausgeführt.");

        var now = Clock();
        if (now - proposal.CreatedAt > ProposalTtl)
        {
            throw new MailPolicyException("Dieser Vorschlag ist abgelaufen — bitte neu anlegen.");
        }
        if (Turn.UserMessageAt is not { } userAt || userAt <= proposal.CreatedAt)
        {
            throw new MailPolicyException(
                "Freigabe fehlt: Der User hat seit dem Vorschlag noch nicht geantwortet. Nenne ihm die Regel und warte auf seine Zustimmung.");
        }

        using var payload = JsonDocument.Parse(proposal.PayloadJson);
        var change = await PrepareAsync(proposal.Kind, proposal.RuleId, payload.RootElement, ct);
        var result = await ExecuteAsync(change, ct);
        await Rules.MarkProposalExecutedAsync(proposal.Id, now, ct);
        return result;
    }
}
