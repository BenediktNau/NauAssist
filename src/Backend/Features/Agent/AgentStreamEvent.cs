using NauAssist.Backend.Features.Mail.Client;
using NauAssist.Backend.Features.Mail.Newsletters;

namespace NauAssist.Backend.Features.Agent;

public abstract record AgentStreamEvent;

public sealed record TokenEvent(string Text) : AgentStreamEvent;
public sealed record ToolStartedEvent(string Name) : AgentStreamEvent;
public sealed record ToolFinishedEvent(string Name, bool Ok) : AgentStreamEvent;
public sealed record ProposalsEvent(IReadOnlyList<SlotInfo> Slots) : AgentStreamEvent;
/// <summary>Newsletter zum Abbestellen; den Klick macht der Nutzer.</summary>
public sealed record NewslettersEvent(IReadOnlyList<NewsletterSender> Newsletters) : AgentStreamEvent;
/// <summary>IsNew: beim Absenden war kein Entwurf offen — der Client öffnet einen.</summary>
public sealed record DraftEvent(string Text, string? Subject, MailRecipient? Recipient = null, bool IsNew = false) : AgentStreamEvent;
public sealed record DoneEvent() : AgentStreamEvent;
public sealed record ErrorEvent(string Message, string? CorrelationId = null) : AgentStreamEvent;
