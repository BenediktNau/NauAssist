using System.Text.Json;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;
using NauAssist.Backend.Features.Mail;
using NauAssist.Backend.Features.Mail.Client;
using NauAssist.Backend.Features.Mail.Rules;

namespace NauAssist.Backend.Endpoints;

/// <summary>
/// Mail-Regeln für die Oberfläche. Nur hier — nach einem eigenen Klick des Nutzers — wird eine
/// Weiterleitung bestätigt; die Agent-Tools haben keinen Weg dorthin.
/// </summary>
public static class MailRulesEndpoints
{
    private static readonly TimeSpan ProposalTtl = TimeSpan.FromHours(24);

    public static IEndpointRouteBuilder MapMailRulesEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/mail/rules");
        group.AddEndpointFilter(MailEndpoints.HandleErrors);

        group.MapGet("/", async (MailRuleRepository rules, IOptions<MailOptions> options, CancellationToken ct) =>
            Results.Ok(new { running = options.Value.Enabled, rules = (await rules.ListAsync(ct)).Select(ToDto) }));

        group.MapPost("/", async (
            RulePayload body, MailRuleRepository rules, SourceAccountRepository accounts, Func<DateTimeOffset> clock,
            CancellationToken ct) =>
        {
            var (conditions, actions) = await ReadAsync(body, accounts, ct);
            if (NeedsConfirmation(actions, body)) return ConfirmationRequired(actions);
            var rule = await rules.CreateAsync(body.Name!, body.AccountId, null, conditions, actions, clock(), ct);
            if (actions.ForwardTo is not null)
            {
                rule = await rules.ConfirmForwardAsync(rule.Id, body.ConfirmForwardTo!, rule.UpdatedAt, clock(), ct) ?? rule;
            }
            return Results.Ok(ToDto(rule));
        });

        group.MapPut("/{id:long}", async (
            long id, RulePayload body, MailRuleRepository rules, SourceAccountRepository accounts, Func<DateTimeOffset> clock,
            CancellationToken ct) =>
        {
            var existing = await rules.GetAsync(id, ct);
            if (existing is null) return Results.NotFound();
            var (conditions, actions) = await ReadAsync(body, accounts, ct);

            // Wer nur den Namen oder eine andere Aktion ändert, muss die Weiterleitung nicht neu bestätigen.
            var sameForward = existing.ForwardConfirmedAt is not null
                && existing.Conditions == conditions
                && existing.AccountId == body.AccountId
                && string.Equals(existing.Actions.ForwardTo, actions.ForwardTo, StringComparison.OrdinalIgnoreCase);
            if (!sameForward && NeedsConfirmation(actions, body)) return ConfirmationRequired(actions);

            var rule = await rules.UpdateAsync(
                id,
                new MailRulePatch(body.Name, body.AccountId, body.AccountId is null, null, null, conditions, actions),
                clock(), ct, MailRuleEditor.User);
            if (rule is null) return Results.NotFound();
            if (!sameForward && actions.ForwardTo is not null)
            {
                rule = await rules.ConfirmForwardAsync(id, body.ConfirmForwardTo!, rule.UpdatedAt, clock(), ct) ?? rule;
            }
            return Results.Ok(ToDto(rule));
        });

        // Bestätigung einer Weiterleitung, die Nau angelegt oder deren Umfang sich geändert hat.
        group.MapPost("/{id:long}/confirm-forward", async (
            long id, ConfirmPayload body, MailRuleRepository rules, Func<DateTimeOffset> clock, CancellationToken ct) =>
        {
            var rule = await rules.ConfirmForwardAsync(id, body.Address ?? "", body.Version, clock(), ct);
            return rule is null
                ? Results.Conflict(new { error = "Die Regel hat sich inzwischen geändert. Bitte neu prüfen." })
                : Results.Ok(ToDto(rule));
        });

        group.MapPost("/{id:long}/enabled", async (
            long id, EnabledPayload body, MailRuleRepository rules, Func<DateTimeOffset> clock, CancellationToken ct) =>
        {
            var rule = await rules.UpdateAsync(
                id, new MailRulePatch(null, null, false, null, body.Enabled, null, null), clock(), ct, MailRuleEditor.User);
            return rule is null ? Results.NotFound() : Results.Ok(ToDto(rule));
        });

        group.MapDelete("/{id:long}", async (long id, MailRuleRepository rules, CancellationToken ct) =>
            await rules.DeleteAsync(id, ct) ? Results.NoContent() : Results.NotFound());

        // Einmal auf den vorhandenen Posteingang anwenden — ohne Weiterleitung (siehe MailRuleEngine).
        group.MapPost("/{id:long}/apply", async (
            long id, MailRuleEngine engine, Func<DateTimeOffset> clock, CancellationToken ct) =>
        {
            var run = await engine.ApplyToExistingAsync(id, clock(), ct);
            return Results.Ok(new { applied = run.Applied, errors = run.Errors });
        });

        // Wie viele der gespiegelten Mails würden die Bedingungen treffen?
        group.MapPost("/preview", async (RulePayload body, MailRuleRepository rules, CancellationToken ct) =>
        {
            var conditions = Conditions(body);
            var hits = conditions.IsEmpty
                ? []
                : (await rules.ListInboxAsync(ct))
                    .Where(m => (body.AccountId is null || m.AccountId == body.AccountId) && MailRuleMatcher.Matches(conditions, m))
                    .OrderByDescending(m => m.ReceivedAt)
                    .ToList();
            return Results.Ok(new
            {
                count = hits.Count,
                examples = hits.Take(3).Select(m => new { from = m.FromName.Length > 0 ? m.FromName : m.FromAddress, subject = m.Subject }),
            });
        });

        // Satz → Regelfelder. Speichert nichts; der Nutzer prüft das Ergebnis im Editor.
        group.MapPost("/parse", async (
            ParsePayload body, MailAiWriter writer, SourceAccountRepository accounts, IMailClientGateway gateway, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Text) || body.Text.Length > 1_000)
            {
                return Results.BadRequest(new { error = "Bitte beschreibe die Regel in einem Satz." });
            }
            var list = (await accounts.ListEnabledAsync(ImapObserver.SourceKey, ct))
                .Where(a => body.AccountId is null || a.Id == body.AccountId);
            var folders = new List<string>();
            foreach (var account in list)
            {
                try
                {
                    folders.AddRange((await gateway.FoldersAsync(account, ct)).Select(f => f.Path));
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    // Ohne Ordnerliste geht es auch, nur ungenauer.
                }
            }
            var draft = await writer.ParseRuleAsync(body.Text, folders.Distinct().ToList(), ct);
            return draft is null
                ? Results.Json(new { error = "Daraus konnte ich keine Regel ableiten." }, statusCode: 502)
                : Results.Ok(ToFields(draft.Name, null, draft.Conditions, draft.Actions));
        }).RequireRateLimiting(ChatEndpoints.LlmRateLimitPolicy);

        group.MapGet("/log", async (MailRuleRepository rules, CancellationToken ct) =>
            Results.Ok((await rules.ListLogAsync(100, ct)).Select(l => new
            {
                id = l.Id,
                ruleId = l.RuleId,
                rule = l.RuleName,
                accountId = l.AccountId,
                subject = l.Subject,
                from = l.FromAddress,
                actions = l.Actions,
                sourceFolder = l.SourceFolder,
                targetFolder = l.TargetFolder,
                appliedAt = l.AppliedAt,
            })));

        // Verschobene Mail zurückholen; die Regel fasst sie danach nicht noch einmal an.
        group.MapPost("/log/{id:long}/undo", async (
            long id, MailRuleRepository rules, SourceAccountRepository accounts, IMailClientGateway gateway, CancellationToken ct) =>
        {
            var entry = await rules.GetLogAsync(id, ct);
            if (entry?.TargetFolder is null || entry.MessageId is null) return Results.NotFound();
            if (await MailEndpoints.FindAccountAsync(accounts, entry.AccountId, ct) is not { } account) return Results.NotFound();
            if (await gateway.FindAsync(account, entry.TargetFolder, entry.MessageId, ct) is not { } uid)
            {
                return Results.NotFound(new { error = $"Die Mail liegt nicht mehr in „{entry.TargetFolder}“." });
            }
            await gateway.MoveAsync(account, entry.TargetFolder, [uid], null, entry.SourceFolder, ct);
            return Results.NoContent();
        });

        // Regel-Vorschläge, die Nau im Chat gemacht hat und auf die noch niemand reagiert hat.
        group.MapGet("/proposals", async (MailRuleRepository rules, Func<DateTimeOffset> clock, CancellationToken ct) =>
            Results.Ok((await rules.ListPendingProposalsAsync(clock() - ProposalTtl, ct)).Select(p => new
            {
                id = p.Id,
                kind = p.Kind,
                ruleId = p.RuleId,
                change = JsonSerializer.Deserialize<JsonElement>(p.PayloadJson),
                createdAt = p.CreatedAt,
            })));

        group.MapPost("/proposals/{id:long}/dismiss", async (
            long id, MailRuleRepository rules, Func<DateTimeOffset> clock, CancellationToken ct) =>
        {
            await rules.DismissProposalAsync(id, clock(), ct);
            return Results.NoContent();
        });

        return app;
    }

    private static bool NeedsConfirmation(MailRuleActions actions, RulePayload body) =>
        actions.ForwardTo is not null
        && !string.Equals(actions.ForwardTo, body.ConfirmForwardTo?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static IResult ConfirmationRequired(MailRuleActions actions) => Results.Conflict(new
    {
        code = "forward_confirmation_required",
        address = actions.ForwardTo,
        error = $"Bitte bestätige zuerst die Weiterleitung an {actions.ForwardTo}.",
    });

    private static async Task<(MailRuleConditions, MailRuleActions)> ReadAsync(
        RulePayload body, SourceAccountRepository accounts, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.Name)) throw new ArgumentException("Bitte gib der Regel einen Namen.");
        if (body.AccountId is { } id && await MailEndpoints.FindAccountAsync(accounts, id, ct) is null)
        {
            throw new ArgumentException("Das Postfach gibt es nicht mehr.");
        }
        MailImportance? importance = body.SetImportance switch
        {
            null or "" => null,
            "high" => MailImportance.High,
            "normal" => MailImportance.Normal,
            "low" => MailImportance.Low,
            _ => throw new ArgumentException("Unbekannte Wichtigkeit."),
        };
        var conditions = Conditions(body);
        var actions = new MailRuleActions(
            Clean(body.MoveToFolder), body.MarkSeen, importance, Clean(body.ForwardTo)?.ToLowerInvariant());
        var valid = MailRuleMatcher.Validate(conditions, actions);
        if (!valid.Ok) throw new ArgumentException(valid.Error);
        if (actions.ForwardTo is not null)
        {
            // Zwischen eigenen Postfächern hin und her wäre eine Schleife.
            var own = await accounts.ListAsync(ImapObserver.SourceKey, ct);
            var sources = own.Where(a => body.AccountId is null || a.Id == body.AccountId);
            if (sources.Any(a => string.Equals(OwnAddress(a), actions.ForwardTo, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("Die Weiterleitung zeigt auf dasselbe Postfach.");
            }
        }
        return (conditions, actions);
    }

    private static string? OwnAddress(SourceAccount a)
    {
        try
        {
            return ImapCredentials.Parse(a.CredentialsJson).EffectiveFromAddress;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static MailRuleConditions Conditions(RulePayload b) => new(
        Clean(b.FromAddress),
        string.IsNullOrWhiteSpace(b.FromDomain) ? null : MailRuleMatcher.NormalizeDomain(b.FromDomain),
        Clean(b.ToContains),
        Clean(b.SubjectContains));

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static object ToFields(string name, long? accountId, MailRuleConditions c, MailRuleActions a) => new
    {
        name,
        accountId,
        fromAddress = c.FromAddress,
        fromDomain = c.FromDomain,
        toContains = c.ToContains,
        subjectContains = c.SubjectContains,
        moveToFolder = a.MoveToFolder,
        markSeen = a.MarkSeen,
        setImportance = a.SetImportance?.ToWire(),
        forwardTo = a.ForwardTo,
    };

    private static object ToDto(MailRule r) => new
    {
        id = r.Id,
        name = r.Name,
        accountId = r.AccountId,
        enabled = r.Enabled,
        fromAddress = r.Conditions.FromAddress,
        fromDomain = r.Conditions.FromDomain,
        toContains = r.Conditions.ToContains,
        subjectContains = r.Conditions.SubjectContains,
        moveToFolder = r.Actions.MoveToFolder,
        markSeen = r.Actions.MarkSeen,
        setImportance = r.Actions.SetImportance?.ToWire(),
        forwardTo = r.Actions.ForwardTo,
        forwardPending = r.ForwardPending,
        version = r.UpdatedAt,
    };

    public sealed record RulePayload(
        string? Name, long? AccountId, string? FromAddress, string? FromDomain, string? ToContains, string? SubjectContains,
        string? MoveToFolder, bool MarkSeen, string? SetImportance, string? ForwardTo, string? ConfirmForwardTo);

    public sealed record ConfirmPayload(string? Address, DateTimeOffset Version);
    public sealed record EnabledPayload(bool Enabled);
    public sealed record ParsePayload(string? Text, long? AccountId);
}
