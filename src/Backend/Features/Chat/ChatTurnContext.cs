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
    /// In diesem Zug hat der Agent Inhalte Dritter gesehen (Mails, Webseiten, Kalendereinladungen,
    /// proaktive Hinweise im Verlauf) — Tools mit dauerhafter Wirkung (z.B. Mail-Regeln) werden dann
    /// nur vorgeschlagen.
    /// </summary>
    public bool UntrustedContentSeen { get; private set; }

    public void Begin(DateTimeOffset userMessageAt)
    {
        UserMessageAt = userMessageAt;
        UntrustedContentSeen = false;
    }

    public void MarkUntrustedContentSeen() => UntrustedContentSeen = true;

    /// <summary>
    /// Tools, deren Ergebnis keine Inhalte Dritter enthält. Jedes andere Tool (Mails, Web, Kalender …)
    /// markiert den Zug als "fremde Inhalte gesehen" — Allow-List statt Deny-List.
    /// </summary>
    private static readonly HashSet<string> TrustedTools = new(StringComparer.Ordinal)
    {
        "list_mail_rules", "create_mail_rule", "update_mail_rule", "delete_mail_rule",
        "confirm_mail_rule_proposal", "list_mail_folders", "set_mail_draft",
    };

    public static bool IsTrustedTool(string name) => TrustedTools.Contains(name);

    /// <summary>
    /// Enthält der Verlauf (chronologisch) eine Assistenten-Nachricht, die nicht auf eine User-Nachricht
    /// folgt — z.B. einen proaktiven Hinweis mit Mail-Betreffen? Die laufende User-Nachricht am Ende
    /// zählt nicht. Ist das Fenster abgeschnitten, ist eine führende Assistenten-Nachricht normal.
    /// </summary>
    public static bool HasUnpromptedAssistantMessage(IReadOnlyList<Message> ordered, bool windowTruncated)
    {
        var count = ordered.Count > 0 && ordered[^1].Role == MessageRole.User ? ordered.Count - 1 : ordered.Count;
        for (var i = 0; i < count; i++)
        {
            if (ordered[i].Role != MessageRole.Assistant) continue;
            if (i == 0)
            {
                if (!windowTruncated) return true;
                continue;
            }
            if (ordered[i - 1].Role == MessageRole.Assistant) return true;
        }
        return false;
    }
}
