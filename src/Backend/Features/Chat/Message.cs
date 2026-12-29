namespace NauAssist.Backend.Features.Chat;

public enum MessageRole
{
    User,
    Assistant,
}

/// <param name="ProposalsJson">Karte unter der Antwort: Terminvorschläge als Liste oder ein Objekt mit <c>newsletters</c>.</param>
public sealed record Message(
    long Id,
    string SessionId,
    MessageRole Role,
    string Content,
    string? ProposalsJson,
    bool Incomplete,
    DateTimeOffset CreatedAt);
