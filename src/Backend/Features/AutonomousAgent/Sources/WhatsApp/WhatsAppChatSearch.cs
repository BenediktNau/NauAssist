using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.ChatSearch;

namespace NauAssist.Backend.Features.AutonomousAgent.Sources.WhatsApp;

/// <summary>
/// Durchsucht die im Sidecar gespeicherten WhatsApp-Nachrichten — nur in Chats, die der User
/// in der Allowlist des Accounts freigegeben hat, und nur in seinen eigenen Sessions.
/// </summary>
public sealed class WhatsAppChatSearch : IChatSearchSource
{
    private readonly SourceAccountRepository _accounts;
    private readonly WhatsAppSessionRepository _sessions;
    private readonly IWhatsAppSidecarClient _client;
    private readonly WhatsAppOptions _options;

    public WhatsAppChatSearch(
        SourceAccountRepository accounts,
        WhatsAppSessionRepository sessions,
        IWhatsAppSidecarClient client,
        IOptions<WhatsAppOptions> options)
    {
        _accounts = accounts;
        _sessions = sessions;
        _client = client;
        _options = options.Value;
    }

    public string Source => WhatsAppObserver.SourceKey;

    public async Task<ChatSearchResult> SearchAsync(ChatSearchQuery query, CancellationToken ct)
    {
        var hits = new List<ChatSearchHit>();
        var chats = new List<string>();
        var truncated = false;
        long? oldest = null;

        foreach (var account in await _accounts.ListEnabledAsync(Source, ct))
        {
            if (account.Allowlist.Count == 0) continue;
            var sessionId = WhatsAppCredentials.Parse(account.CredentialsJson).SessionId;
            if (!await _sessions.IsOwnedAsync(sessionId, ct)) continue;

            var result = await _client.SearchAsync(
                sessionId,
                new WhatsAppSearchRequest(
                    account.Allowlist,
                    query.Terms,
                    query.Chat,
                    query.From?.ToUnixTimeMilliseconds(),
                    query.To?.ToUnixTimeMilliseconds(),
                    query.Limit),
                ct)
                ?? throw new InvalidOperationException($"WhatsApp-Session von Account {account.Id} ist im Sidecar unbekannt.");

            chats.AddRange(result.Chats);
            truncated |= result.Truncated;
            if (result.OldestTs is { } ts && (oldest is null || ts < oldest)) oldest = ts;
            hits.AddRange(result.Messages.Select(m => new ChatSearchHit(
                Source,
                m.ChatName ?? m.ChatId,
                string.IsNullOrEmpty(m.SenderName) ? m.Sender : m.SenderName,
                m.FromMe,
                m.Text.Length > _options.MaxBodyChars ? m.Text[.._options.MaxBodyChars] + "…" : m.Text,
                DateTimeOffset.FromUnixTimeMilliseconds(m.Ts))));
        }

        return new ChatSearchResult(
            hits.OrderByDescending(h => h.SentAt).ToList(),
            truncated,
            chats,
            oldest is { } o ? DateTimeOffset.FromUnixTimeMilliseconds(o) : null);
    }
}
