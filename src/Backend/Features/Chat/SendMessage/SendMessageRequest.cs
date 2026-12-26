using Mediator;

namespace NauAssist.Backend.Features.Chat.SendMessage;

/// <param name="DraftAccountId">Postfach für einen Mail-Entwurf; gesetzt, wenn der Client Entwürfe öffnen kann.</param>
public sealed record SendMessageRequest(
    string SessionId, string UserText, ChatViewContext? View = null, long? DraftAccountId = null) : IStreamCommand<SseEvent>;
