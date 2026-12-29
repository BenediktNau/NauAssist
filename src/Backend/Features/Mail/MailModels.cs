namespace NauAssist.Backend.Features.Mail;

/// <summary>Logische Ordnernamen, die der Gateway auf die echten Server-Ordner auflöst.</summary>
public static class MailFolders
{
    public const string Inbox = "inbox";
    public const string Sent = "sent";
    public const string Trash = "trash";
    public const string Archive = "archive";
    public const string Drafts = "drafts";
    public const string Junk = "junk";

    /// <summary>„Alle Nachrichten“ bei Gmail: enthält auch, was in anderen Ordnern liegt.</summary>
    public const string All = "all";
}

/// <summary>Kopfdaten einer Mail, wie sie der Server liefert (ohne vollen Body).</summary>
public sealed record MailSummary(
    string Folder,
    uint UidValidity,
    uint Uid,
    string? MessageId,
    string? InReplyTo,
    IReadOnlyList<string> References,
    string FromAddress,
    string FromName,
    string ToAddresses,
    string Subject,
    string Snippet,
    DateTimeOffset ReceivedAt,
    bool Seen,
    bool Answered,
    bool Automated,
    bool Newsletter = false);

/// <summary>Ergebnis eines Abgleichs: jüngste Mails aus Posteingang und Gesendet.</summary>
public sealed record MailFetchResult(
    IReadOnlyList<MailSummary> Inbox,
    IReadOnlyList<MailSummary> Sent);

/// <summary>Eine Mail inklusive (gekürztem) Text.</summary>
public sealed record MailContent(MailSummary Summary, string Body);

/// <summary>
/// Erwartete Identität einer Mail bei einer Aktion auf eine früher ermittelte UID. Eine UID gilt
/// nur zusammen mit der UIDVALIDITY ihres Ordners; die Message-ID sichert zusätzlich ab, dass
/// unter der UID noch dieselbe Mail liegt (z.B. nach einem Wechsel des Postfachs).
/// </summary>
public sealed record MailIdentity(uint UidValidity, string? MessageId);

/// <summary>Ergebnis einer Verschiebung.</summary>
public sealed record MailMoveResult(
    string? MessageId,
    string Subject,
    string FromAddress,
    string SourceFolder,
    string TargetFolder);

public sealed record MailTriageInfo(string? Importance, bool NeedsReply, string? Reason);

public enum MailDirection
{
    In,
    Out,
}

public enum MailImportance
{
    High,
    Normal,
    Low,
}

/// <summary>Gespiegelte Mail inklusive Einstufung und Antwort-Status.</summary>
public sealed record MailMessage(
    long Id,
    long AccountId,
    string Folder,
    uint UidValidity,
    uint Uid,
    MailDirection Direction,
    string? MessageId,
    string? InReplyTo,
    IReadOnlyList<string> References,
    string FromAddress,
    string FromName,
    string ToAddresses,
    string Subject,
    string Snippet,
    DateTimeOffset ReceivedAt,
    bool Seen,
    bool Answered,
    bool Automated,
    DateTimeOffset? TriagedAt,
    MailImportance? Importance,
    bool NeedsReply,
    string? TriageReason,
    DateTimeOffset? RepliedAt,
    DateTimeOffset? NudgedAt,
    DateTimeOffset? DismissedAt);

/// <summary>Der Agent hat eine Regel des Mail-Assistenten verletzt (z.B. Löschen ohne Freigabe).</summary>
public sealed class MailPolicyException : Exception
{
    public MailPolicyException(string message) : base(message) { }
}

internal static class MailImportanceExtensions
{
    public static string ToWire(this MailImportance i) => i switch
    {
        MailImportance.High => "high",
        MailImportance.Low => "low",
        _ => "normal",
    };

    public static MailImportance ParseWire(string? s) => s?.Trim().ToLowerInvariant() switch
    {
        "high" or "hoch" => MailImportance.High,
        "low" or "niedrig" => MailImportance.Low,
        _ => MailImportance.Normal,
    };
}
