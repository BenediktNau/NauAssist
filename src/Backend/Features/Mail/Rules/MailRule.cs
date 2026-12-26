namespace NauAssist.Backend.Features.Mail.Rules;

/// <summary>Bedingungen einer Mail-Regel. Gesetzte Felder werden UND-verknüpft.</summary>
public sealed record MailRuleConditions(string? FromAddress, string? FromDomain, string? ToContains, string? SubjectContains)
{
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(FromAddress)
        && string.IsNullOrWhiteSpace(FromDomain)
        && string.IsNullOrWhiteSpace(ToContains)
        && string.IsNullOrWhiteSpace(SubjectContains);
}

/// <summary>
/// Aktionen einer Mail-Regel. Bewusst ohne Löschen. <see cref="ForwardTo"/> wirkt erst, wenn der
/// Nutzer es selbst im Mail-Client bestätigt hat (<see cref="MailRule.ForwardConfirmedAt"/>).
/// </summary>
public sealed record MailRuleActions(
    string? MoveToFolder, bool MarkSeen, MailImportance? SetImportance, string? ForwardTo = null)
{
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(MoveToFolder) && !MarkSeen && SetImportance is null && string.IsNullOrWhiteSpace(ForwardTo);
}

/// <summary>
/// Eine Mail-Regel. <see cref="EffectiveFrom"/> ist der Stichtag: im laufenden Abgleich greift die
/// Regel nur für Mails, die danach eingegangen sind (neu gesetzt, wenn sich die Bedingungen ändern).
/// </summary>
public sealed record MailRule(
    long Id,
    string Name,
    long? AccountId,
    int Priority,
    bool Enabled,
    MailRuleConditions Conditions,
    MailRuleActions Actions,
    DateTimeOffset EffectiveFrom,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ForwardConfirmedAt = null)
{
    /// <summary>Leitet diese Regel tatsächlich weiter?</summary>
    public bool ForwardActive => Enabled && !string.IsNullOrWhiteSpace(Actions.ForwardTo) && ForwardConfirmedAt is not null;

    /// <summary>Weiterleitung eingetragen, aber (noch) nicht bestätigt.</summary>
    public bool ForwardPending => !string.IsNullOrWhiteSpace(Actions.ForwardTo) && ForwardConfirmedAt is null;
}

/// <summary>Ergebnis aller Regeln für eine Mail.</summary>
public sealed record MailRuleOutcome(
    MailRule? MoveRule,
    bool MarkSeen,
    MailImportance? Importance,
    IReadOnlyList<MailRule> Matched)
{
    public bool IsEmpty => Matched.Count == 0;
}

public sealed record MailRuleValidation(bool Ok, string? Error)
{
    public static readonly MailRuleValidation Valid = new(true, null);
    public static MailRuleValidation Fail(string error) => new(false, error);
}
