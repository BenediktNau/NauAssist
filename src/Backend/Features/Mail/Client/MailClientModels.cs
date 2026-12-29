using NauAssist.Backend.Features.Mail.Newsletters;

namespace NauAssist.Backend.Features.Mail.Client;

/// <summary>
/// Ein Ordner für den Mail-Client. <see cref="Kind"/> ist die logische Rolle
/// (inbox, drafts, sent, archive, junk, trash, all, flagged) oder null bei eigenen Ordnern.
/// </summary>
public sealed record MailFolderInfo(string Path, string Name, string? Kind, int Unread, int Total);

public sealed record MailListQuery(string? Text, bool UnreadOnly, bool FlaggedOnly);

/// <summary>Kopfzeile in der Nachrichtenliste.</summary>
public sealed record MailListEntry(
    string Folder,
    uint UidValidity,
    uint Uid,
    string? MessageId,
    string FromAddress,
    string FromName,
    string ToAddresses,
    string Subject,
    string Snippet,
    DateTimeOffset ReceivedAt,
    bool Seen,
    bool Flagged,
    bool Answered,
    bool HasAttachments);

/// <summary>Einträge nach UID absteigend; <see cref="HasMore"/>: es gibt ältere als den letzten.</summary>
public sealed record MailPage(IReadOnlyList<MailListEntry> Items, bool HasMore);

public sealed record MailPerson(string Name, string Address);

public sealed record MailAttachmentInfo(string PartId, string FileName, string ContentType, long Size);

public sealed record MailFull(
    MailListEntry Entry,
    IReadOnlyList<MailPerson> To,
    IReadOnlyList<MailPerson> Cc,
    IReadOnlyList<MailPerson> ReplyTo,
    IReadOnlyList<string> References,
    string Text,
    string? Html,
    IReadOnlyList<MailAttachmentInfo> Attachments,
    UnsubscribeInfo? Unsubscribe = null);

public sealed record MailAttachmentContent(string FileName, string ContentType, byte[] Data);

/// <summary>Ergebnis einer Verschiebung; <see cref="Uids"/> sind die neuen UIDs, soweit der Server sie meldet.</summary>
public sealed record MailClientMove(string TargetFolder, IReadOnlyList<uint> Uids);
