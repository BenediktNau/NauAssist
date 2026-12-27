namespace NauAssist.Backend.Features.ChatSearch;

/// <summary>
/// Ein angebundener Chat-Dienst, dessen Nachrichten durchsuchbar sind. Jede Implementierung
/// durchsucht nur Chats, die der aktuelle User freigegeben hat. Ein weiterer Dienst (z.B. Discord)
/// braucht nur eine Implementierung und die Registrierung in Program.cs — das Tool
/// <c>search_chats</c> fragt alle registrierten Quellen ab.
/// </summary>
public interface IChatSearchSource
{
    /// <summary>Kennung des Dienstes, z.B. <c>whatsapp</c>.</summary>
    string Source { get; }

    Task<ChatSearchResult> SearchAsync(ChatSearchQuery query, CancellationToken ct);

    /// <summary>
    /// Lädt ein Foto aus einem Treffer (<see cref="ChatSearchHit.PhotoId"/>). Prüft die Freigabe des Chats
    /// erneut; <see cref="ArgumentException"/> mit verständlichem Grund, wenn es nicht geht.
    /// </summary>
    Task<byte[]> GetPhotoAsync(string photoId, CancellationToken ct) =>
        throw new ArgumentException("Diese Quelle kennt keine Fotos.");
}

/// <param name="Terms">Treffer, wenn mindestens ein Begriff vorkommt. Leer = alle Nachrichten.</param>
/// <param name="Chat">Nur Chats, deren Name diesen Text enthält.</param>
/// <param name="From">Inklusiv.</param>
/// <param name="To">Exklusiv.</param>
/// <param name="PhotosOnly">Nur Nachrichten mit Foto.</param>
public sealed record ChatSearchQuery(
    IReadOnlyList<string> Terms,
    string? Chat,
    DateTimeOffset? From,
    DateTimeOffset? To,
    int Limit,
    bool PhotosOnly = false);

public sealed record ChatSearchHit(
    string Source,
    string Chat,
    string? Sender,
    bool FromMe,
    string Text,
    DateTimeOffset SentAt,
    string? PhotoId = null);

/// <param name="Hits">Neueste zuerst.</param>
/// <param name="Truncated">Es gäbe mehr Treffer als das Limit.</param>
/// <param name="Chats">Namen der durchsuchten Chats (nach dem Chat-Filter).</param>
/// <param name="Oldest">So weit reichen die gespeicherten Nachrichten dieser Chats zurück.</param>
/// <param name="Unavailable">Konten der Quelle, die nicht durchsucht werden konnten (Teilausfall).</param>
public sealed record ChatSearchResult(
    IReadOnlyList<ChatSearchHit> Hits,
    bool Truncated,
    IReadOnlyList<string> Chats,
    DateTimeOffset? Oldest,
    IReadOnlyList<string>? Unavailable = null);
