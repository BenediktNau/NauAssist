using System.Globalization;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.ChatSearch;

namespace NauAssist.Backend.Features.AutonomousAgent.Sources.WhatsApp;

/// <summary>
/// Durchsucht die im Sidecar gespeicherten WhatsApp-Nachrichten — nur in Chats, die der User
/// freigegeben hat (<see cref="WhatsAppChatScope"/>), und nur in seinen eigenen Sessions.
/// </summary>
public sealed class WhatsAppChatSearch : IChatSearchSource
{
    private readonly SourceAccountRepository _accounts;
    private readonly WhatsAppSessionRepository _sessions;
    private readonly IWhatsAppSidecarClient _client;
    private readonly WhatsAppOptions _options;
    private readonly ILogger<WhatsAppChatSearch> _logger;

    public WhatsAppChatSearch(
        SourceAccountRepository accounts,
        WhatsAppSessionRepository sessions,
        IWhatsAppSidecarClient client,
        IOptions<WhatsAppOptions> options,
        ILogger<WhatsAppChatSearch> logger)
    {
        _accounts = accounts;
        _sessions = sessions;
        _client = client;
        _options = options.Value;
        _logger = logger;
    }

    public string Source => WhatsAppObserver.SourceKey;

    public async Task<byte[]> GetPhotoAsync(string photoId, CancellationToken ct)
    {
        var parts = photoId.Split('-');
        var account = parts.Length == 2 && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var seq)
            ? (await _accounts.ListEnabledAsync(Source, ct)).FirstOrDefault(a => a.Id.ToString(CultureInfo.InvariantCulture) == parts[0])
            : null;
        if (account is null || new WhatsAppChatScope(account).IsEmpty) throw new ArgumentException("Unbekannte photo_id.");

        var sessionId = WhatsAppCredentials.Parse(account.CredentialsJson).SessionId;
        if (!await _sessions.IsOwnedAsync(sessionId, ct)) throw new ArgumentException("Unbekannte photo_id.");
        return await _client.GetPhotoAsync(
            sessionId,
            long.Parse(parts[1], CultureInfo.InvariantCulture),
            new WhatsAppPhotoRequest(account.Allowlist, account.AllDirectChats, account.Blocklist),
            ct);
    }

    public async Task<ChatSearchResult> SearchAsync(ChatSearchQuery query, CancellationToken ct)
    {
        var hits = new List<ChatSearchHit>();
        var chats = new List<string>();
        var truncated = false;
        long? oldest = null;
        var unavailable = new List<string>();
        var searched = 0;
        Exception? lastError = null;

        foreach (var account in await _accounts.ListEnabledAsync(Source, ct))
        {
            if (new WhatsAppChatScope(account).IsEmpty) continue;
            var sessionId = WhatsAppCredentials.Parse(account.CredentialsJson).SessionId;
            if (!await _sessions.IsOwnedAsync(sessionId, ct)) continue;

            WhatsAppSearchResult result;
            try
            {
                result = await _client.SearchAsync(
                    sessionId,
                    new WhatsAppSearchRequest(
                        account.Allowlist,
                        query.Terms,
                        query.Chat,
                        query.From?.ToUnixTimeMilliseconds(),
                        query.To?.ToUnixTimeMilliseconds(),
                        query.Limit,
                        account.AllDirectChats,
                        account.Blocklist,
                        query.PhotosOnly),
                    ct)
                    ?? throw new InvalidOperationException($"WhatsApp-Session von Account {account.Id} ist im Sidecar unbekannt.");
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Ein defektes Konto darf die Treffer der übrigen nicht verwerfen.
                _logger.LogWarning(ex, "Chat-Suche in WhatsApp-Account {Id} fehlgeschlagen.", account.Id);
                unavailable.Add($"{Source} ({account.DisplayName})");
                lastError = ex;
                continue;
            }

            searched++;
            chats.AddRange(result.Chats);
            truncated |= result.Truncated;
            if (result.OldestTs is { } ts && (oldest is null || ts < oldest)) oldest = ts;
            hits.AddRange(result.Messages.Select(m => new ChatSearchHit(
                Source,
                m.ChatName ?? m.ChatId,
                string.IsNullOrEmpty(m.SenderName) ? m.Sender : m.SenderName,
                m.FromMe,
                m.Text.Length > _options.MaxBodyChars ? m.Text[.._options.MaxBodyChars] + "…" : m.Text,
                DateTimeOffset.FromUnixTimeMilliseconds(m.Ts),
                m.Photo ? $"{account.Id}-{m.Seq}" : null)));
        }

        if (searched == 0 && lastError is not null)
        {
            throw new InvalidOperationException("Kein WhatsApp-Account konnte durchsucht werden.", lastError);
        }

        return new ChatSearchResult(
            hits.OrderByDescending(h => h.SentAt).ToList(),
            truncated,
            chats,
            oldest is { } o ? DateTimeOffset.FromUnixTimeMilliseconds(o) : null,
            unavailable);
    }
}
