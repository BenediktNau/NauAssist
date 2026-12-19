using Mediator;
using NauAssist.Backend.Features.Calendar;
using NauAssist.Backend.Features.Calendar.Categories;
using NauAssist.Backend.Features.Calendar.CreateEvent;
using NauAssist.Backend.Features.Calendar.DeleteEvent;
using NauAssist.Backend.Features.Calendar.GetCalendarRange;
using NauAssist.Backend.Features.Calendar.Google;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Calendar.LookupFreeSlots;
using NauAssist.Backend.Features.Calendar.UpdateEvent;
using NauAssist.Backend.Features.Rules;
using NauAssist.Backend.Features.Settings;

namespace NauAssist.Backend.Endpoints;

public static class CalendarEndpoints
{
    private const int MaxRangeDays = 400;
    private const int MaxSlotRangeDays = 90;
    private const int MaxDurationMinutes = 24 * 60;

    public static IEndpointRouteBuilder MapCalendarEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/calendar/range", async (
            DateTimeOffset from,
            DateTimeOffset to,
            IMediator mediator,
            CancellationToken ct) =>
        {
            if (to <= from)
            {
                return Results.BadRequest(new { error = "to muss nach from liegen." });
            }
            if ((to - from).TotalDays > MaxRangeDays)
            {
                return Results.BadRequest(new { error = $"Range > {MaxRangeDays} Tagen nicht unterstützt." });
            }

            try
            {
                var response = await mediator.Send(new GetCalendarRangeRequest(from, to), ct);
                var dtos = response.Events.Select(MapEvent).ToArray();
                return Results.Ok(new CalendarRangeDto(dtos));
            }
            catch (CalendarEventNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (CalendarConflictException ex)
            {
                return Results.Json(
                    new { error = ex.Message, code = "conflict" },
                    statusCode: StatusCodes.Status409Conflict);
            }
            catch (NotAuthenticatedException ex)
            {
                return Results.Json(
                    new { error = ex.Message, code = "not_connected" },
                    statusCode: StatusCodes.Status409Conflict);
            }
        });

        app.MapPost("/api/calendar/events", async (
            CreateEventPayload payload,
            IMediator mediator,
            CancellationToken ct) =>
        {
            try
            {
                var response = await mediator.Send(
                    new CreateEventRequest(
                        Title: payload.Title,
                        Start: payload.Start,
                        End: payload.End,
                        Description: payload.Description,
                        Location: payload.Location,
                        IsAllDay: payload.IsAllDay,
                        Category: payload.Category,
                        IsImportant: payload.IsImportant),
                    ct);
                return Results.Created(
                    $"/api/calendar/events/{response.EventId}",
                    new { id = response.EventId });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (CalendarEventNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (CalendarConflictException ex)
            {
                return Results.Json(
                    new { error = ex.Message, code = "conflict" },
                    statusCode: StatusCodes.Status409Conflict);
            }
            catch (NotAuthenticatedException ex)
            {
                return Results.Json(
                    new { error = ex.Message, code = "not_connected" },
                    statusCode: StatusCodes.Status409Conflict);
            }
        });

        app.MapDelete("/api/calendar/events/{eventId}", async (
            string eventId,
            string? scope,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var parsedScope = ParseScope(scope);
            if (parsedScope is null)
            {
                return Results.BadRequest(new { error = "scope muss 'instance' oder 'series' sein." });
            }

            try
            {
                await mediator.Send(new DeleteEventRequest(eventId, parsedScope.Value), ct);
                return Results.NoContent();
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (CalendarEventNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (CalendarConflictException ex)
            {
                return Results.Json(
                    new { error = ex.Message, code = "conflict" },
                    statusCode: StatusCodes.Status409Conflict);
            }
            catch (NotAuthenticatedException ex)
            {
                return Results.Json(
                    new { error = ex.Message, code = "not_connected" },
                    statusCode: StatusCodes.Status409Conflict);
            }
        });

        app.MapPatch("/api/calendar/events/{eventId}", async (
            string eventId,
            string? scope,
            UpdateEventPayload payload,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var parsedScope = ParseScope(scope);
            if (parsedScope is null)
            {
                return Results.BadRequest(new { error = "scope muss 'instance' oder 'series' sein." });
            }

            try
            {
                var update = new EventUpdate(
                    Title: payload.Title,
                    Start: payload.Start,
                    End: payload.End,
                    Description: payload.Description,
                    Location: payload.Location,
                    IsAllDay: payload.IsAllDay,
                    Category: payload.Category,
                    // "" = zurück auf automatisch; sonst hat der Nutzer gewählt.
                    CategorySource: payload.Category is null ? null : payload.Category.Length == 0 ? TagSource.None : TagSource.User,
                    IsImportant: payload.ImportanceAuto == true ? null : payload.IsImportant,
                    ImportanceSource: payload.ImportanceAuto == true
                        ? TagSource.None
                        : payload.IsImportant is null ? null : TagSource.User);

                await mediator.Send(new UpdateEventRequest(eventId, update, parsedScope.Value), ct);
                return Results.NoContent();
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (CalendarEventNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (CalendarConflictException ex)
            {
                return Results.Json(
                    new { error = ex.Message, code = "conflict" },
                    statusCode: StatusCodes.Status409Conflict);
            }
            catch (NotAuthenticatedException ex)
            {
                return Results.Json(
                    new { error = ex.Message, code = "not_connected" },
                    statusCode: StatusCodes.Status409Conflict);
            }
        });

        app.MapPost("/api/calendar/free-slots", async (
            FindFreeSlotsPayload payload,
            IMediator mediator,
            CancellationToken ct) =>
        {
            if (payload.To <= payload.From)
            {
                return Results.BadRequest(new { error = "to muss nach from liegen." });
            }
            if ((payload.To - payload.From).TotalDays > MaxSlotRangeDays)
            {
                return Results.BadRequest(new { error = $"Range > {MaxSlotRangeDays} Tagen nicht unterstützt." });
            }
            if (payload.DurationMinutes <= 0 || payload.DurationMinutes > MaxDurationMinutes)
            {
                return Results.BadRequest(new { error = "durationMinutes muss zwischen 1 und 1440 liegen." });
            }

            try
            {
                var response = await mediator.Send(
                    new LookupFreeSlotsRequest(payload.From, payload.To, payload.DurationMinutes),
                    ct);
                var dtos = response.Annotations.Select(MapAnnotation).ToArray();
                return Results.Ok(new FreeSlotsDto(dtos));
            }
            catch (CalendarEventNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (CalendarConflictException ex)
            {
                return Results.Json(
                    new { error = ex.Message, code = "conflict" },
                    statusCode: StatusCodes.Status409Conflict);
            }
            catch (NotAuthenticatedException ex)
            {
                return Results.Json(
                    new { error = ex.Message, code = "not_connected" },
                    statusCode: StatusCodes.Status409Conflict);
            }
        });

        MapCategoryEndpoints(app);
        return app;
    }

    private static void MapCategoryEndpoints(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/calendar/categories", async (
            IEventCategoryStore store,
            IAppSettingsRepository settings,
            CancellationToken ct) =>
        {
            return Results.Ok(new CategoriesDto(
                Categories: await store.GetAsync(ct),
                Supported: await settings.GetCalendarProviderAsync(ct) == CalendarProviderKind.CalDav,
                LlmConfigured: await settings.IsLlmConfiguredAsync(ct)));
        });

        app.MapPut("/api/calendar/categories", async (
            CategoriesPayload payload,
            IEventCategoryStore store,
            CategorizationQueue queue,
            IUserContext user,
            Func<DateTimeOffset> clock,
            CancellationToken ct) =>
        {
            try
            {
                await store.SetAsync(payload.Categories ?? [], ct);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            // Neue Liste → kommende Termine gleich einordnen.
            var now = clock();
            queue.Enqueue(new CategorizationJob(user.UserId, now.AddDays(-7), now.AddDays(60)));
            return Results.Ok(new { categories = await store.GetAsync(ct) });
        });

        app.MapPost("/api/calendar/categories/suggest", async (
            EventCategorizer categorizer,
            Func<DateTimeOffset> clock,
            CancellationToken ct) =>
        {
            var blocker = await categorizer.CheckAsync(needCategories: false, ct);
            if (blocker != CategorizeBlocker.None) return Blocked(blocker);
            try
            {
                return Results.Ok(new { categories = await categorizer.SuggestAsync(clock(), ct) });
            }
            catch (InvalidOperationException ex)
            {
                return Results.Json(new { error = ex.Message, code = "llm_failed" }, statusCode: StatusCodes.Status502BadGateway);
            }
            catch (NotAuthenticatedException ex)
            {
                return Results.Json(new { error = ex.Message, code = "not_connected" }, statusCode: StatusCodes.Status409Conflict);
            }
        });

        app.MapPost("/api/calendar/categorize", async (
            CategorizePayload payload,
            EventCategorizer categorizer,
            CancellationToken ct) =>
        {
            if (payload.To <= payload.From)
            {
                return Results.BadRequest(new { error = "to muss nach from liegen." });
            }
            if ((payload.To - payload.From).TotalDays > MaxSlotRangeDays)
            {
                return Results.BadRequest(new { error = $"Range > {MaxSlotRangeDays} Tagen nicht unterstützt." });
            }
            var blocker = await categorizer.CheckAsync(needCategories: true, ct);
            if (blocker != CategorizeBlocker.None) return Blocked(blocker);
            try
            {
                var result = await categorizer.CategorizeAsync(payload.From, payload.To, payload.ReevaluateAi, ct);
                return Results.Ok(result);
            }
            catch (NotAuthenticatedException ex)
            {
                return Results.Json(new { error = ex.Message, code = "not_connected" }, statusCode: StatusCodes.Status409Conflict);
            }
        });
    }

    private static IResult Blocked(CategorizeBlocker blocker) => blocker switch
    {
        CategorizeBlocker.NotCalDav => Results.Json(
            new { error = "Kategorien gibt es nur für CalDAV-Kalender.", code = "not_caldav" }, statusCode: StatusCodes.Status409Conflict),
        CategorizeBlocker.NoCategories => Results.Json(
            new { error = "Lege zuerst Kategorien an.", code = "no_categories" }, statusCode: StatusCodes.Status409Conflict),
        _ => Results.Json(
            new { error = "Kein Sprachmodell eingerichtet.", code = "llm_missing" }, statusCode: StatusCodes.Status409Conflict),
    };

    public sealed record CategoriesPayload(IReadOnlyList<EventCategory>? Categories);

    public sealed record CategorizePayload(DateTimeOffset From, DateTimeOffset To, bool ReevaluateAi = false);

    private sealed record CategoriesDto(IReadOnlyList<EventCategory> Categories, bool Supported, bool LlmConfigured);

    private static CalendarEventDto MapEvent(CalendarEvent ev) => new(
        Id: ev.Id,
        Title: ev.Title,
        Start: ev.Start,
        End: ev.End,
        Description: ev.Description,
        Location: ev.Location,
        IsAllDay: ev.IsAllDay,
        IsSeriesInstance: ev.IsSeriesInstance,
        Category: ev.Category,
        CategorySource: SourceKey(ev.CategorySource),
        IsImportant: ev.IsImportant,
        ImportanceSource: SourceKey(ev.ImportanceSource));

    private static string SourceKey(TagSource s) => s switch
    {
        TagSource.Ai => "ai",
        TagSource.User => "user",
        _ => "none",
    };

    private static FreeSlotDto MapAnnotation(SlotAnnotation a) => new(
        Start: a.Slot.Start,
        End: a.Slot.End,
        Status: a.Status switch
        {
            AnnotationStatus.Passes => "passes",
            AnnotationStatus.SoftViolation => "soft",
            AnnotationStatus.HardViolation => "hard",
            _ => "passes",
        },
        ViolatedBy: a.ViolatedBy?.Text);

    public sealed record FindFreeSlotsPayload(
        DateTimeOffset From,
        DateTimeOffset To,
        int DurationMinutes);

    public sealed record CreateEventPayload(
        string Title,
        DateTimeOffset Start,
        DateTimeOffset End,
        string? Description,
        string? Location,
        bool IsAllDay = false,
        string? Category = null,
        bool? IsImportant = null);

    public sealed record UpdateEventPayload(
        string? Title,
        DateTimeOffset? Start,
        DateTimeOffset? End,
        string? Description,
        string? Location,
        bool? IsAllDay,
        string? Category = null,
        bool? IsImportant = null,
        bool? ImportanceAuto = null);

    /// <summary>
    /// scope: null/leer/"instance" → Instance, "series" → Series, alles andere → null.
    /// </summary>
    private static EventScope? ParseScope(string? raw) => raw?.ToLowerInvariant() switch
    {
        null or "" or "instance" => EventScope.Instance,
        "series" => EventScope.Series,
        _ => null,
    };

    private sealed record CalendarRangeDto(IReadOnlyList<CalendarEventDto> Events);

    private sealed record CalendarEventDto(
        string Id,
        string Title,
        DateTimeOffset Start,
        DateTimeOffset End,
        string? Description,
        string? Location,
        bool IsAllDay,
        bool IsSeriesInstance,
        string? Category,
        string CategorySource,
        bool IsImportant,
        string ImportanceSource);

    private sealed record FreeSlotsDto(IReadOnlyList<FreeSlotDto> Slots);

    private sealed record FreeSlotDto(
        DateTimeOffset Start,
        DateTimeOffset End,
        string Status,
        string? ViolatedBy);
}
