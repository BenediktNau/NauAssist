namespace NauAssist.Backend.Features.Chat;

/// <summary>Mail, die der Nutzer beim Chatten offen hat.</summary>
public sealed record ChatViewMail(long AccountId, string Folder, uint Uid);

/// <summary>Entwurf, an dem der Nutzer gerade schreibt.</summary>
public sealed record ChatViewDraft(string? To, string? Subject, string? Body);

public sealed record ChatViewListItem(
    long AccountId, string Folder, uint Uid, string? From, string? Subject, string? Date, bool Unread);

/// <summary>
/// Was der Nutzer beim Absenden einer Schnellchat-Nachricht vor sich sieht. Kommt vom Client und
/// enthält Inhalte Dritter (Mails) — der Chat-Zug gilt damit als "fremde Inhalte gesehen".
/// </summary>
public sealed record ChatViewContext(
    string? Page,
    string? Location,
    ChatViewMail? Mail,
    ChatViewDraft? Draft,
    IReadOnlyList<ChatViewListItem>? List,
    string? Selection);

/// <summary>Aufbereiteter Ansichts-Block für den Agenten.</summary>
public sealed record AgentView(string Block, bool DraftOpen);
