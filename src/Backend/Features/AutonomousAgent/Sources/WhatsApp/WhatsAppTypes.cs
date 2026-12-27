namespace NauAssist.Backend.Features.AutonomousAgent.Sources.WhatsApp;

/// <summary>Antwort von <c>POST /sessions</c>.</summary>
public sealed record WhatsAppSession(string SessionId, string State);

/// <summary>
/// Antwort von <c>GET /sessions/:id</c>, abgefragt während der Kopplung. <see cref="Linking"/>: gekoppelt,
/// die Verbindung wird gerade neu aufgebaut.
/// </summary>
public sealed record WhatsAppSessionStatus(
    string State, string? Qr, string? Phone, string? PairingCode = null, string? PairingPhone = null, bool Linking = false);

/// <summary>Antwort von <c>POST /sessions/:id/pairing-code</c>: Code und Nummer oder ein Fehlerkürzel.</summary>
public sealed record WhatsAppPairingCode(string? Code, string? Phone, string? Error = null);

/// <summary>
/// Ein Chat aus <c>GET /sessions/:id/chats</c> für die Auswahl. <see cref="Aliases"/>: alle Kennungen,
/// unter denen WhatsApp ihn führt.
/// </summary>
public sealed record WhatsAppChat(string ChatId, string Name, IReadOnlyList<string>? Aliases = null);

/// <summary>
/// Eine gepufferte Nachricht aus <c>GET /sessions/:id/messages</c>. <see cref="ChatAliases"/>: alle
/// Kennungen des Chats; null = der Sidecar konnte sie nicht nachschlagen.
/// </summary>
public sealed record WhatsAppMessage(
    long Seq,
    string MsgId,
    string ChatId,
    string? ChatName,
    string? Sender,
    string? SenderName,
    string Text,
    long Ts,
    bool FromMe,
    IReadOnlyList<string>? ChatAliases = null,
    bool Photo = false);

/// <summary>Seite + neuer Cursor aus <c>GET /sessions/:id/messages</c>.</summary>
public sealed record WhatsAppMessagePage(IReadOnlyList<WhatsAppMessage> Messages, long Cursor);

/// <summary>Body von <c>POST /sessions/:id/search</c>. Zeiten in Unix-ms, <c>To</c> exklusiv.</summary>
public sealed record WhatsAppSearchRequest(
    IReadOnlyList<string> ChatIds,
    IReadOnlyList<string> Terms,
    string? Chat,
    long? From,
    long? To,
    int Limit,
    bool AllDirect = false,
    IReadOnlyList<string>? ExcludeIds = null,
    bool PhotosOnly = false);

/// <summary>Body von <c>POST /sessions/:id/photos/:seq</c>: die Freigabe, gegen die der Sidecar prüft.</summary>
public sealed record WhatsAppPhotoRequest(
    IReadOnlyList<string> ChatIds, bool AllDirect, IReadOnlyList<string> ExcludeIds);

/// <summary>Suchtreffer (neueste zuerst) samt Namen der durchsuchten Chats.</summary>
public sealed record WhatsAppSearchResult(
    IReadOnlyList<WhatsAppMessage> Messages,
    bool Truncated,
    IReadOnlyList<string> Chats,
    long? OldestTs);

/// <summary>Ergebnis einer onWhatsApp-Auflösung: kanonische JID + optionale LID-Form.</summary>
public sealed record WhatsAppResolveResult(string ChatId, string? Lid, bool Exists);
