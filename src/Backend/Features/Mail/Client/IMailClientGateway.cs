using MimeKit;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.Mail.Newsletters;

namespace NauAssist.Backend.Features.Mail.Client;

/// <summary>Bis zu welcher Mail der Posteingang schon gesehen wurde.</summary>
public sealed record InboxMark(uint UidValidity, uint LastUid);

public sealed record InboxNews(InboxMark Mark, IReadOnlyList<MailSummary> Mails);

/// <summary>
/// Postfach-Zugriff für den Mail-Client. Im Unterschied zu <see cref="IMailGateway"/> (Agent) stehen
/// hinter jedem Aufruf ein Klick des Nutzers — deshalb ist hier auch der Papierkorb als Ziel erlaubt.
/// Endgültiges Löschen gibt es auch hier nicht. Ordner: logischer Name oder Server-Pfad.
/// </summary>
public interface IMailClientGateway
{
    Task<IReadOnlyList<MailFolderInfo>> FoldersAsync(SourceAccount account, CancellationToken ct);

    Task<MailPage> ListAsync(
        SourceAccount account, string folder, MailListQuery query, uint? beforeUid, int limit, CancellationToken ct);

    /// <summary>
    /// Personen (Von, An, Cc) aus den neuesten Mails des Ordners, in deren Kopfzeilen alle
    /// <paramref name="nameParts"/> vorkommen. Leer, wenn es den Ordner nicht gibt.
    /// </summary>
    Task<IReadOnlyList<MailContactHit>> PeopleAsync(
        SourceAccount account, string folder, IReadOnlyList<string> nameParts, CancellationToken ct);

    /// <summary>
    /// Was seit <paramref name="since"/> im Posteingang ankam. Ohne Merker (oder nach einem Neuaufbau des
    /// Postfachs) kommt nur der aktuelle Stand zurück, keine Mails.
    /// </summary>
    Task<InboxNews> InboxNewsAsync(SourceAccount account, InboxMark? since, CancellationToken ct);

    /// <summary>
    /// Newsletter-Mails aus allen Ordnern außer Gesendet, Entwürfe und Papierkorb. Mit <paramref name="senders"/>
    /// (Teile von Name oder Adresse) auch automatische Mails ohne Abbestell-Angabe und solche aus dem Spam-Ordner.
    /// </summary>
    Task<IReadOnlyList<NewsletterMail>> NewslettersAsync(
        SourceAccount account, IReadOnlyList<string> senders, DateTimeOffset? since, CancellationToken ct);

    Task<MailFull?> OpenAsync(SourceAccount account, string folder, uint uid, CancellationToken ct);

    Task<MailAttachmentContent?> AttachmentAsync(
        SourceAccount account, string folder, uint uid, string partId, CancellationToken ct);

    /// <summary>Setzt Markierungen; null = unverändert.</summary>
    Task SetFlagsAsync(
        SourceAccount account, string folder, IReadOnlyList<uint> uids, uint? uidValidity,
        bool? seen, bool? flagged, bool? answered, CancellationToken ct);

    Task<MailClientMove> MoveAsync(
        SourceAccount account, string folder, IReadOnlyList<uint> uids, uint? uidValidity,
        string target, CancellationToken ct);

    Task<uint?> FindAsync(SourceAccount account, string folder, string messageId, CancellationToken ct);

    Task<MailFolderInfo> CreateFolderAsync(SourceAccount account, string name, CancellationToken ct);

    /// <summary>
    /// Welche der Ordner der Mailserver selbst für eine Plus-Adresse angelegt hat: Pfad → Adresse
    /// (siehe <see cref="PlusAddress"/>). Schaut nur in die neuesten Mails jedes Ordners.
    /// </summary>
    Task<IReadOnlyDictionary<string, string>> PlusFoldersAsync(
        SourceAccount account, IReadOnlyList<MailFolderInfo> folders, CancellationToken ct);

    /// <summary>Benennt einen eigenen Ordner um; Systemordner sind tabu.</summary>
    Task<MailFolderInfo> RenameFolderAsync(SourceAccount account, string folder, string name, CancellationToken ct);

    /// <summary>Löscht einen eigenen Ordner ohne Unterordner. Seine Mails wandern vorher in den Papierkorb.</summary>
    Task DeleteFolderAsync(SourceAccount account, string folder, CancellationToken ct);

    /// <summary>Die vollständige Nachricht (zum Weiterleiten mit Anhängen).</summary>
    Task<MimeMessage?> LoadRawAsync(SourceAccount account, string folder, uint uid, CancellationToken ct);

    /// <summary>Legt eine Kopie in "Gesendet" ab.</summary>
    Task AppendSentAsync(SourceAccount account, MimeMessage message, CancellationToken ct);
}
