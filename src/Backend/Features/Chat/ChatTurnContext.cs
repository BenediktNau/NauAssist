namespace NauAssist.Backend.Features.Chat;

/// <summary>
/// Der Chat-Zug, in dem gerade gearbeitet wird (pro Request-Scope). Gesetzt vom
/// <c>SendMessageHandler</c>, sobald die User-Nachricht gespeichert ist. In Hintergrund-Läufen
/// bleibt <see cref="UserMessageAt"/> null — Tools, die eine Freigabe des Users brauchen,
/// können daran erkennen, dass kein User diesen Lauf ausgelöst hat.
/// </summary>
public sealed class ChatTurnContext
{
    /// <summary>Zeitpunkt der User-Nachricht, die diesen Zug ausgelöst hat.</summary>
    public DateTimeOffset? UserMessageAt { get; private set; }

    /// <summary>
    /// In diesem Zug hat der Agent Mailinhalte (Text, Betreff, Snippets) gesehen. Mails stammen von
    /// Dritten — Tools mit dauerhafter Wirkung (z.B. Mail-Regeln) werden dann nur vorgeschlagen.
    /// </summary>
    public bool MailContentSeen { get; private set; }

    public void Begin(DateTimeOffset userMessageAt)
    {
        UserMessageAt = userMessageAt;
        MailContentSeen = false;
    }

    public void MarkMailContentSeen() => MailContentSeen = true;
}
