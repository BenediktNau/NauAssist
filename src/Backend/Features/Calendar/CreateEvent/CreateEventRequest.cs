using Mediator;

namespace NauAssist.Backend.Features.Calendar.CreateEvent;

public sealed record CreateEventRequest(
    string Title,
    DateTimeOffset Start,
    DateTimeOffset End,
    string? Description,
    string? Location,
    bool IsAllDay = false,
    string? Category = null,
    bool? IsImportant = null) : IRequest<CreateEventResponse>;

public sealed record CreateEventResponse(string EventId);
