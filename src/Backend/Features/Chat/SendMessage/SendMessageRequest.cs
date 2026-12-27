using Mediator;
using NauAssist.Backend.Features.Infrastructure.Llm;

namespace NauAssist.Backend.Features.Chat.SendMessage;

/// <param name="DraftAccountId">Postfach für einen Mail-Entwurf; gesetzt, wenn der Client Entwürfe öffnen kann.</param>
public sealed record SendMessageRequest(
    string SessionId, string UserText, ChatViewContext? View = null, long? DraftAccountId = null,
    IReadOnlyList<LlmImage>? Images = null) : IStreamCommand<SseEvent>;
