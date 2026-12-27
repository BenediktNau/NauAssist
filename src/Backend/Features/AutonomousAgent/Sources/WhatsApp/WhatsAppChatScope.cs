namespace NauAssist.Backend.Features.AutonomousAgent.Sources.WhatsApp;

/// <summary>
/// Welche Chats eines WhatsApp-Kontos der Agent lesen darf: die einzeln freigegebenen und auf
/// Wunsch alle Einzelchats. Ausnahmen gehen immer vor.
/// </summary>
public sealed class WhatsAppChatScope
{
    private readonly HashSet<string> _allowed;
    private readonly HashSet<string> _excluded;
    private readonly bool _allDirect;

    public WhatsAppChatScope(SourceAccount account)
    {
        _allowed = account.Allowlist.Select(WhatsAppJid.Normalize).ToHashSet(StringComparer.Ordinal);
        _excluded = account.Blocklist.Select(WhatsAppJid.Normalize).ToHashSet(StringComparer.Ordinal);
        _allDirect = account.AllDirectChats;
    }

    public bool IsEmpty => !_allDirect && _allowed.Count == 0;

    public bool HasExclusions => _excluded.Count > 0;

    /// <param name="chatId">Kennung, unter der die Nachricht ankam.</param>
    /// <param name="aliases">Alle Kennungen desselben Chats (Nummer und LID), soweit bekannt.</param>
    public bool Includes(string chatId, IReadOnlyList<string>? aliases = null)
    {
        var ids = (aliases ?? []).Append(chatId).Select(WhatsAppJid.Normalize).ToList();
        if (ids.Any(_excluded.Contains)) return false;
        return ids.Any(_allowed.Contains) || (_allDirect && WhatsAppJid.IsDirectChat(chatId));
    }
}
