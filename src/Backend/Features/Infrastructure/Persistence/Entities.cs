using NauAssist.Backend.Features.Infrastructure.Auth;

namespace NauAssist.Backend.Features.Infrastructure.Persistence;

// Persistenz-Entities: je Tabelle eine schlichte Klasse. Enums und JSON-Felder bleiben
// als Text gespeichert (Wire-Format wie bisher); die Repositories mappen auf die Domain-Typen.

public sealed class AppSettingRow
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}

public sealed class UserSettingRow
{
    public string UserId { get; set; } = "";
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}

public sealed class UserRow
{
    public string Id { get; set; } = "";
    public string? Username { get; set; }
    public string? Email { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastSeenAt { get; set; }
}

public sealed class MessageRow
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public string SessionId { get; set; } = "";
    public string Role { get; set; } = "";
    public string Content { get; set; } = "";
    public string? ProposalsJson { get; set; }
    public bool Incomplete { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Foto zu einer Chat-Nachricht; wird nach kurzer Zeit gelöscht.</summary>
public sealed class MessageImageRow
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public long MessageId { get; set; }
    public string ContentType { get; set; } = "";
    public byte[] Data { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ChatClearMarkerRow
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public string SessionId { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class AuditLogRow
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public long? TriggeringMessageId { get; set; }
    public string ToolName { get; set; } = "";
    public string ToolArgsJson { get; set; } = "";
    public string ResultJson { get; set; } = "";
    public string? ProviderEventId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class RuleRow
{
    public long Id { get; set; }
    public string UserId { get; set; } = DefaultUser.Id;
    public string Text { get; set; } = "";
    public int DaysOfWeek { get; set; }
    public string? TimeRangeStart { get; set; }
    public string? TimeRangeEnd { get; set; }
    public string Hardness { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class GoogleOAuthRow
{
    public string Key { get; set; } = "";
    public byte[] Value { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class SuggestionRow
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public string Source { get; set; } = "";
    public string SourceRef { get; set; } = "";
    public string Intent { get; set; } = "";
    public string? Topic { get; set; }
    public string? Requester { get; set; }
    public string? QuotedText { get; set; }
    public string SlotsJson { get; set; } = "[]";
    public string DraftReply { get; set; } = "";
    public string Status { get; set; } = "";
    public int? PickedSlot { get; set; }
    public string? ReplyMetadataJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? RespondedAt { get; set; }
}

public sealed class SourceAccountRow
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public string Kind { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string CredentialsJson { get; set; } = "";
    public string AllowlistJson { get; set; } = "[]";
    /// <summary>Nur WhatsApp: alle Einzelchats freigegeben, auch neue.</summary>
    public bool AllDirectChats { get; set; }
    /// <summary>Nur WhatsApp: ausgenommene Chats; null = keine.</summary>
    public string? BlocklistJson { get; set; }
    public bool Enabled { get; set; } = true;
    /// <summary>Kennfarbe des Postfachs im Mail-Client (#rrggbb); null = automatisch.</summary>
    public string? Color { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class SourceCursorRow
{
    public string UserId { get; set; } = "";
    public string Source { get; set; } = "";

    /// <summary>0 = Cursor ohne Account-Bezug (Teil des Primärschlüssels, daher nie NULL).</summary>
    public long AccountId { get; set; }
    public string Cursor { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class PushSubscriptionRow
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public string P256dh { get; set; } = "";
    public string Auth { get; set; } = "";
    public string? UserAgent { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsed { get; set; }
}

public sealed class WatchJobRow
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Goal { get; set; } = "";
    public string Kind { get; set; } = "";
    public string SpecJson { get; set; } = "";
    public string ScheduleJson { get; set; } = "";
    public string NotifyJson { get; set; } = "";
    public string BudgetJson { get; set; } = "";
    public string Status { get; set; } = "active";
    public DateTimeOffset? LastCheckedAt { get; set; }
    public DateTimeOffset NextDueAt { get; set; }
    public int CheckCount { get; set; }
    public int ConsecutiveErrors { get; set; }
    public string? LastResultJson { get; set; }
    public string? FiredHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class MailMessageRow
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public long AccountId { get; set; }
    public string Folder { get; set; } = "";
    public long UidValidity { get; set; }
    public long Uid { get; set; }
    public string Direction { get; set; } = "in";
    public string? MessageId { get; set; }
    public string? InReplyTo { get; set; }
    public string ReferencesJson { get; set; } = "[]";
    public string FromAddress { get; set; } = "";
    public string FromName { get; set; } = "";
    public string ToAddresses { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Snippet { get; set; } = "";
    public DateTimeOffset ReceivedAt { get; set; }
    public bool Seen { get; set; }
    public bool Answered { get; set; }
    public bool Automated { get; set; }
    public DateTimeOffset? TriagedAt { get; set; }
    public string? Importance { get; set; }
    public bool NeedsReply { get; set; }
    public string? TriageReason { get; set; }
    public DateTimeOffset? RepliedAt { get; set; }
    public DateTimeOffset? NudgedAt { get; set; }
    public DateTimeOffset? DismissedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Mail-Regeln geprüft (NULL = noch offen).</summary>
    public DateTimeOffset? RulesCheckedAt { get; set; }

    /// <summary>Von einer Regel gesetzte Wichtigkeit; hat Vorrang vor der LLM-Einstufung.</summary>
    public string? RuleImportance { get; set; }

    /// <summary>Fehlgeschlagene Regel-Durchläufe für diese Mail.</summary>
    public int RuleAttempts { get; set; }
}

public sealed class MailRuleRow
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public string Name { get; set; } = "";
    public long? AccountId { get; set; }
    public int Priority { get; set; }
    public bool Enabled { get; set; } = true;
    public string? FromAddress { get; set; }
    public string? FromDomain { get; set; }
    public string? ToContains { get; set; }
    public string? SubjectContains { get; set; }
    public string? MoveToFolder { get; set; }
    public bool MarkSeen { get; set; }
    public string? SetImportance { get; set; }
    public string? ForwardTo { get; set; }
    /// <summary>Wann der Nutzer die Weiterleitung selbst bestätigt hat; null = es wird nichts weitergeleitet.</summary>
    public DateTimeOffset? ForwardConfirmedAt { get; set; }
    public DateTimeOffset EffectiveFrom { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Entwurf bzw. Postausgang des Mail-Clients.</summary>
public sealed class MailDraftRow
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public long AccountId { get; set; }
    public string Status { get; set; } = "draft";
    public string ContentJson { get; set; } = "{}";
    public DateTimeOffset? SendAt { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class MailRuleLogRow
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public long RuleId { get; set; }
    public string RuleName { get; set; } = "";
    public long AccountId { get; set; }
    public string MailKey { get; set; } = "";
    public string? MessageId { get; set; }
    public string Subject { get; set; } = "";
    public string FromAddress { get; set; } = "";
    public string Actions { get; set; } = "";
    public string SourceFolder { get; set; } = "";
    public string? TargetFolder { get; set; }
    public DateTimeOffset AppliedAt { get; set; }
}

public sealed class MailRuleProposalRow
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public string Kind { get; set; } = "";
    public long? RuleId { get; set; }
    public string PayloadJson { get; set; } = "{}";
    public string Status { get; set; } = "pending";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ExecutedAt { get; set; }
}

public sealed class MailDeletionRequestRow
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public string ItemsJson { get; set; } = "[]";
    public string Reason { get; set; } = "";
    public string Status { get; set; } = "pending";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ExecutedAt { get; set; }
}

public sealed class MailTrashLogRow
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public long AccountId { get; set; }
    public string? MessageId { get; set; }
    public string Subject { get; set; } = "";
    public string FromAddress { get; set; } = "";
    public string OriginalFolder { get; set; } = "";
    public DateTimeOffset TrashedAt { get; set; }
    public DateTimeOffset? RestoredAt { get; set; }
}

public sealed class WhatsAppSessionRow
{
    public string SessionId { get; set; } = "";
    public string UserId { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
