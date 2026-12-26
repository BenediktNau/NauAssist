using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Mail.Rules;

/// <summary>Änderung an einer Regel; null = unverändert. <see cref="ClearAccount"/> setzt "alle Postfächer".</summary>
public sealed record MailRulePatch(
    string? Name,
    long? AccountId,
    bool ClearAccount,
    int? Priority,
    bool? Enabled,
    MailRuleConditions? Conditions,
    MailRuleActions? Actions);

public sealed record MailRuleLogEntry(
    long RuleId,
    string RuleName,
    long AccountId,
    string MailKey,
    string? MessageId,
    string Subject,
    string FromAddress,
    string Actions,
    string SourceFolder,
    string? TargetFolder,
    DateTimeOffset AppliedAt,
    long Id = 0);

/// <summary>Wer eine Regel ändert. Nur der Nutzer selbst kann Weiterleitungen bestätigen.</summary>
public enum MailRuleEditor
{
    /// <summary>Über ein Agent-Tool: jede Änderung an einer Weiterleitung hebt die Bestätigung auf.</summary>
    Agent,

    /// <summary>Über die Oberfläche des Mail-Clients.</summary>
    User,
}

public sealed record MailRuleProposal(long Id, string Kind, long? RuleId, string PayloadJson, DateTimeOffset CreatedAt);

/// <summary>Regeln, Protokoll, Vorschläge und Prüf-Markierung im Spiegel — immer user-getrennt.</summary>
public sealed class MailRuleRepository
{
    /// <summary>Ab so vielen Fehlversuchen gilt eine Mail als geprüft.</summary>
    public const int MaxAttempts = 3;

    private readonly AppDb _db;
    private readonly IUserContext _user;

    public MailRuleRepository(AppDb db, IUserContext user)
    {
        _db = db;
        _user = user;
    }

    public async Task<IReadOnlyList<MailRule>> ListAsync(CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.MailRules.AsNoTracking()
            .Where(r => r.UserId == userId)
            .ToListAsync(ct);
        return rows.OrderBy(r => r.Priority).ThenBy(r => r.Id).Select(Map).ToList();
    }

    public async Task<MailRule?> GetAsync(long id, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var row = await db.MailRules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id && r.UserId == userId, ct);
        return row is null ? null : Map(row);
    }

    public async Task<MailRule> CreateAsync(
        string name,
        long? accountId,
        int? priority,
        MailRuleConditions c,
        MailRuleActions a,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var effectivePriority = priority ?? ((await db.MailRules.Where(r => r.UserId == userId)
            .Select(r => (int?)r.Priority).MaxAsync(ct)) ?? 0) + 10;

        var row = new MailRuleRow
        {
            UserId = userId,
            Name = name.Trim(),
            AccountId = accountId,
            Priority = effectivePriority,
            Enabled = true,
            EffectiveFrom = now,
            CreatedAt = now,
            UpdatedAt = now,
        };
        Apply(row, c);
        Apply(row, a);
        db.MailRules.Add(row);
        await db.SaveChangesAsync(ct);
        return Map(row);
    }

    /// <summary>
    /// Ändert eine Regel. Die Bestätigung einer Weiterleitung gilt für genau das, was der Nutzer
    /// gesehen hat: ändern sich Adresse, Bedingungen oder Postfach, muss er neu bestätigen. Schaltet
    /// der Agent eine pausierte Weiterleitung wieder ein, ebenfalls.
    /// </summary>
    public async Task<MailRule?> UpdateAsync(
        long id, MailRulePatch patch, DateTimeOffset now, CancellationToken ct,
        MailRuleEditor editor = MailRuleEditor.Agent)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var row = await db.MailRules.FirstOrDefaultAsync(r => r.Id == id && r.UserId == userId, ct);
        if (row is null) return null;

        var before = Scope(row);
        var wasEnabled = row.Enabled;

        if (!string.IsNullOrWhiteSpace(patch.Name)) row.Name = patch.Name.Trim();
        if (patch.ClearAccount) row.AccountId = null;
        else if (patch.AccountId is not null) row.AccountId = patch.AccountId;
        if (patch.Priority is not null) row.Priority = patch.Priority.Value;
        if (patch.Enabled is not null) row.Enabled = patch.Enabled.Value;
        if (patch.Conditions is not null)
        {
            var old = Scope(row);
            Apply(row, patch.Conditions);
            // Unverändert gespeicherte Bedingungen sollen keine wartenden Mails aussperren.
            if (editor == MailRuleEditor.Agent || Scope(row) != old) row.EffectiveFrom = now;
        }
        if (patch.Actions is not null) Apply(row, patch.Actions);
        if (Scope(row) != before || (editor == MailRuleEditor.Agent && row.Enabled && !wasEnabled))
        {
            row.ForwardConfirmedAt = null;
        }
        row.UpdatedAt = now;

        await db.SaveChangesAsync(ct);
        return Map(row);
    }

    /// <summary>
    /// Bestätigung der Weiterleitung durch den Nutzer. Gilt nur, wenn die Regel noch genau so ist, wie
    /// er sie gesehen hat (<paramref name="address"/>, <paramref name="seenVersion"/>). Darf
    /// ausschließlich vom Endpoint der Oberfläche gerufen werden, nie von einem Agent-Tool.
    /// </summary>
    public async Task<MailRule?> ConfirmForwardAsync(
        long id, string address, DateTimeOffset seenVersion, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var row = await db.MailRules.FirstOrDefaultAsync(r => r.Id == id && r.UserId == userId, ct);
        if (row?.ForwardTo is null
            || !string.Equals(row.ForwardTo, address.Trim(), StringComparison.OrdinalIgnoreCase)
            || row.UpdatedAt.ToUnixTimeMilliseconds() != seenVersion.ToUnixTimeMilliseconds())
        {
            return null;
        }
        row.ForwardConfirmedAt = now;
        // Mails, die vor der Bestätigung eingingen, werden nicht nachträglich weitergeleitet.
        row.EffectiveFrom = now;
        await db.SaveChangesAsync(ct);
        return Map(row);
    }

    public async Task<bool> DeleteAsync(long id, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        return await db.MailRules.Where(r => r.Id == id && r.UserId == userId).ExecuteDeleteAsync(ct) > 0;
    }

    /// <summary>Posteingangs-Mails, die die Regeln noch nicht gesehen haben (älteste zuerst).</summary>
    public async Task<IReadOnlyList<MailMessage>> ListUncheckedInboxAsync(int limit, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.MailMessages.AsNoTracking()
            .Where(m => m.UserId == userId && m.Direction == "in" && m.RulesCheckedAt == null)
            .OrderBy(m => m.Id)
            .Take(limit)
            .ToListAsync(ct);
        return rows.Select(MailRepository.Map).ToList();
    }

    public async Task<IReadOnlyList<MailMessage>> ListInboxAsync(CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.MailMessages.AsNoTracking()
            .Where(m => m.UserId == userId && m.Direction == "in")
            .OrderBy(m => m.Id)
            .ToListAsync(ct);
        return rows.Select(MailRepository.Map).ToList();
    }

    public async Task MarkCheckedAsync(long mailId, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        await db.MailMessages.Where(m => m.Id == mailId && m.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.RulesCheckedAt, (DateTimeOffset?)now), ct);
    }

    /// <summary>Zählt einen Fehlversuch; ab <see cref="MaxAttempts"/> gilt die Mail als geprüft.</summary>
    public async Task<int> RecordFailureAsync(long mailId, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var row = await db.MailMessages.FirstOrDefaultAsync(m => m.Id == mailId && m.UserId == userId, ct);
        if (row is null) return 0;
        row.RuleAttempts++;
        if (row.RuleAttempts >= MaxAttempts) row.RulesCheckedAt = now;
        await db.SaveChangesAsync(ct);
        return row.RuleAttempts;
    }

    public async Task SetRuleImportanceAsync(long mailId, MailImportance importance, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var wire = importance.ToWire();
        await db.MailMessages.Where(m => m.Id == mailId && m.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.RuleImportance, wire), ct);
    }

    /// <summary>Welche (Regel, Postfach, Mail-Schlüssel)-Kombinationen schon einmal angewendet wurden.</summary>
    public async Task<IReadOnlySet<(long RuleId, long AccountId, string MailKey)>> HandledKeysAsync(
        IReadOnlyCollection<string> mailKeys, CancellationToken ct)
    {
        if (mailKeys.Count == 0) return new HashSet<(long, long, string)>();
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var keys = mailKeys.Distinct().ToList();
        var rows = await db.MailRuleLog.AsNoTracking()
            .Where(l => l.UserId == userId && keys.Contains(l.MailKey))
            .Select(l => new { l.RuleId, l.AccountId, l.MailKey })
            .ToListAsync(ct);
        return rows.Select(r => (r.RuleId, r.AccountId, r.MailKey)).ToHashSet();
    }

    public async Task AddLogAsync(MailRuleLogEntry e, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        db.MailRuleLog.Add(new MailRuleLogRow
        {
            UserId = _user.UserId,
            RuleId = e.RuleId,
            RuleName = e.RuleName,
            AccountId = e.AccountId,
            MailKey = e.MailKey,
            MessageId = e.MessageId,
            Subject = e.Subject,
            FromAddress = e.FromAddress,
            Actions = e.Actions,
            SourceFolder = e.SourceFolder,
            TargetFolder = e.TargetFolder,
            AppliedAt = e.AppliedAt,
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<MailRuleLogEntry>> ListLogAsync(int limit, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.MailRuleLog.AsNoTracking()
            .Where(l => l.UserId == userId)
            .OrderByDescending(l => l.Id)
            .Take(limit)
            .ToListAsync(ct);
        return rows.Select(l => new MailRuleLogEntry(
            l.RuleId, l.RuleName, l.AccountId, l.MailKey, l.MessageId, l.Subject, l.FromAddress,
            l.Actions, l.SourceFolder, l.TargetFolder, l.AppliedAt, l.Id)).ToList();
    }

    public async Task<MailRuleLogEntry?> GetLogAsync(long id, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var l = await db.MailRuleLog.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct);
        return l is null ? null : new MailRuleLogEntry(
            l.RuleId, l.RuleName, l.AccountId, l.MailKey, l.MessageId, l.Subject, l.FromAddress,
            l.Actions, l.SourceFolder, l.TargetFolder, l.AppliedAt, l.Id);
    }

    public async Task<MailRuleProposal> AddProposalAsync(
        string kind, long? ruleId, string payloadJson, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var row = new MailRuleProposalRow
        {
            UserId = _user.UserId,
            Kind = kind,
            RuleId = ruleId,
            PayloadJson = payloadJson,
            Status = "pending",
            CreatedAt = now,
        };
        db.MailRuleProposals.Add(row);
        await db.SaveChangesAsync(ct);
        return Map(row);
    }

    public async Task<MailRuleProposal?> GetPendingProposalAsync(long id, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var row = await db.MailRuleProposals.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id && p.UserId == userId && p.Status == "pending", ct);
        return row is null ? null : Map(row);
    }

    public async Task<IReadOnlyList<MailRuleProposal>> ListPendingProposalsAsync(DateTimeOffset notBefore, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        var rows = await db.MailRuleProposals.AsNoTracking()
            .Where(p => p.UserId == userId && p.Status == "pending")
            .OrderBy(p => p.Id)
            .ToListAsync(ct);
        return rows.Where(p => p.CreatedAt >= notBefore).Select(Map).ToList();
    }

    public async Task DismissProposalAsync(long id, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        await db.MailRuleProposals.Where(p => p.Id == id && p.UserId == userId && p.Status == "pending")
            .ExecuteUpdateAsync(s => s
                .SetProperty(p => p.Status, "dismissed")
                .SetProperty(p => p.ExecutedAt, (DateTimeOffset?)now), ct);
    }

    public async Task MarkProposalExecutedAsync(long id, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var userId = _user.UserId;
        await db.MailRuleProposals.Where(p => p.Id == id && p.UserId == userId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(p => p.Status, "executed")
                .SetProperty(p => p.ExecutedAt, (DateTimeOffset?)now), ct);
    }

    private static void Apply(MailRuleRow row, MailRuleConditions c)
    {
        row.FromAddress = Clean(c.FromAddress);
        row.FromDomain = string.IsNullOrWhiteSpace(c.FromDomain) ? null : MailRuleMatcher.NormalizeDomain(c.FromDomain);
        row.ToContains = Clean(c.ToContains);
        row.SubjectContains = Clean(c.SubjectContains);
    }

    private static void Apply(MailRuleRow row, MailRuleActions a)
    {
        row.MoveToFolder = Clean(a.MoveToFolder);
        row.MarkSeen = a.MarkSeen;
        row.SetImportance = a.SetImportance?.ToWire();
        row.ForwardTo = Clean(a.ForwardTo)?.ToLowerInvariant();
    }

    /// <summary>Alles, worauf sich eine Weiterleitungs-Bestätigung bezieht.</summary>
    private static (long?, string?, string?, string?, string?, string?) Scope(MailRuleRow r) =>
        (r.AccountId, r.FromAddress, r.FromDomain, r.ToContains, r.SubjectContains, r.ForwardTo);

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static MailRule Map(MailRuleRow r) => new(
        r.Id,
        r.Name,
        r.AccountId,
        r.Priority,
        r.Enabled,
        new MailRuleConditions(r.FromAddress, r.FromDomain, r.ToContains, r.SubjectContains),
        new MailRuleActions(
            r.MoveToFolder,
            r.MarkSeen,
            r.SetImportance is null ? null : MailImportanceExtensions.ParseWire(r.SetImportance),
            r.ForwardTo),
        r.EffectiveFrom,
        r.CreatedAt,
        r.UpdatedAt,
        r.ForwardConfirmedAt);

    private static MailRuleProposal Map(MailRuleProposalRow p) => new(p.Id, p.Kind, p.RuleId, p.PayloadJson, p.CreatedAt);
}
