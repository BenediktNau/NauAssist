namespace NauAssist.Backend.Features.AutonomousAgent;

public sealed record Suggestion(
    long Id,
    string Source,
    string SourceRef,
    string Intent,
    string? Topic,
    string? Requester,
    string? QuotedText,
    IReadOnlyList<SuggestionSlot> Slots,
    string DraftReply,
    SuggestionStatus Status,
    int? PickedSlot,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? RespondedAt,
    IReadOnlyDictionary<string, string>? ReplyMetadata = null)
{
    /// <summary>Alle vorgeschlagenen Zeiten sind vorbei — dann gibt es nichts mehr zu entscheiden.</summary>
    public bool IsPast(DateTimeOffset now) =>
        Slots.Count > 0
        && PickedSlot is null
        && Slots.All(s => (Intent == Classification.Intents.EventConfirmation ? s.End : s.Start) <= now);
}
