using NauAssist.Backend.Features.Agent;
using NauAssist.Backend.Features.Mail.Client;
using NauAssist.Backend.Features.Mail.Newsletters;

namespace NauAssist.Backend.Features.Chat;

public abstract record SseEvent(string EventName);

public sealed record SseToken(string Text) : SseEvent("token");
public sealed record SseToolStarted(string Name) : SseEvent("tool_started");
public sealed record SseToolFinished(string Name, bool Ok) : SseEvent("tool_finished");
public sealed record SseProposals(IReadOnlyList<SlotInfo> Slots) : SseEvent("proposals");
/// <summary>Alle Newsletter, die dieser Lauf bisher zur Auswahl stellt.</summary>
public sealed record SseNewsletters(IReadOnlyList<NewsletterSender> Newsletters) : SseEvent("newsletters");
/// <summary>Neuer Text für den offenen Mail-Entwurf bzw. (IsNew) für einen neuen, ggf. mit gefundenem Empfänger.</summary>
public sealed record SseDraft(string Text, string? Subject, MailRecipient? Recipient = null, bool IsNew = false) : SseEvent("draft");
public sealed record SseDone(long MessageId) : SseEvent("done");
/// <summary>Fehler im Lauf. Code: <c>agent</c> (Meldung des Agenten), <c>cancelled</c> (gestoppt), <c>restart</c> (Server-Neustart), <c>internal</c> (unerwartet).</summary>
public sealed record SseError(string Message, string? CorrelationId = null, string Code = "agent") : SseEvent("error");

/// <summary>Lebenszeichen bei Stille, damit Proxys und Client die Verbindung nicht für tot halten.</summary>
public sealed record SsePing() : SseEvent("ping");
