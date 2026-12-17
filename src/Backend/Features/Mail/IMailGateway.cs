using NauAssist.Backend.Features.AutonomousAgent.Sources;

namespace NauAssist.Backend.Features.Mail;

/// <summary>
/// Zugriff auf ein Postfach. Ordner-Parameter akzeptieren die logischen Namen aus
/// <see cref="MailFolders"/> oder einen echten Ordnernamen des Servers.
/// Bewusst gibt es keine Methode, die Mails endgültig löscht — "Löschen" heißt
/// immer: in den Papierkorb verschieben.
/// </summary>
public interface IMailGateway
{
    Task<MailFetchResult> FetchRecentAsync(SourceAccount account, DateTimeOffset since, CancellationToken ct);

    Task<IReadOnlyList<string>> ListFoldersAsync(SourceAccount account, CancellationToken ct);

    Task<IReadOnlyList<MailSummary>> SearchAsync(
        SourceAccount account, string folder, string? query, int limit, CancellationToken ct);

    Task<MailContent?> ReadAsync(SourceAccount account, string folder, uint uid, CancellationToken ct);

    /// <summary>
    /// Verschiebt eine Mail. Ist der Zielordner der Papierkorb und <paramref name="allowTrashTarget"/>
    /// false, wirft die Methode <see cref="MailPolicyException"/>. Ist <paramref name="expected"/>
    /// gesetzt, wird nur verschoben, wenn unter der UID noch genau diese Mail liegt — sonst
    /// <see cref="MailPolicyException"/>.
    /// </summary>
    Task<MailMoveResult> MoveAsync(
        SourceAccount account,
        string folder,
        uint uid,
        string targetFolder,
        bool createTargetIfMissing,
        bool allowTrashTarget,
        CancellationToken ct,
        MailIdentity? expected = null);

    Task SetSeenAsync(SourceAccount account, string folder, uint uid, bool seen, CancellationToken ct);
}
