using NauAssist.Backend.Features.Settings;
using Mediator;
using NauAssist.Backend.Features.Chat;
using NauAssist.Backend.Features.Chat.ChatHistory;
using NauAssist.Backend.Features.Chat.ClearSession;
using NauAssist.Backend.Features.Chat.SendMessage;

namespace NauAssist.Backend.Endpoints;

public static class ChatEndpoints
{
    private const string DefaultSessionId = ChatSessions.Default;

    /// <summary>Obergrenze pro Chat-Nachricht — schützt LLM-Kontext und -Kosten vor Riesen-Eingaben.</summary>
    public const int MaxMessageChars = 8_000;

    /// <summary>Name der Rate-Limit-Policy für LLM-auslösende Endpoints (siehe Program.cs).</summary>
    public const string LlmRateLimitPolicy = "llm";

    public static IEndpointRouteBuilder MapChatEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/chat", async (
            SendMessagePayload payload,
            IMediator mediator,
            IAppSettingsRepository settings,
            HttpContext ctx,
            CancellationToken ct) =>
        {
            // Vor dem SSE-Stream prüfen: ohne eigenes Modell gibt es keinen Chat (und nie das des Betreibers).
            if (!await settings.IsLlmConfiguredAsync(ct))
            {
                await LlmNotConfiguredMiddleware.WriteAsync(ctx.Response, ct);
                return;
            }

            if (string.IsNullOrWhiteSpace(payload.Message))
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                await ctx.Response.WriteAsJsonAsync(new { error = "message_required" }, ct);
                return;
            }
            if (payload.Message.Length > MaxMessageChars)
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                await ctx.Response.WriteAsJsonAsync(new { error = "message_too_long", maxLength = MaxMessageChars }, ct);
                return;
            }

            ctx.Response.Headers.ContentType = "text/event-stream";
            ctx.Response.Headers.CacheControl = "no-cache";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";

            var writer = new SseWriter(ctx.Response.Body);
            var request = new SendMessageRequest(DefaultSessionId, payload.Message);

            await foreach (var ev in mediator.CreateStream(request, ct).WithCancellation(ct))
            {
                await writer.WriteAsync(ev, ct);
            }
        }).RequireRateLimiting(LlmRateLimitPolicy);

        app.MapPost("/api/chat/clear", async (IMediator mediator, CancellationToken ct) =>
        {
            var response = await mediator.Send(new ClearSessionRequest(DefaultSessionId), ct);
            return Results.Ok(new ClearMarkerDto(response.Id, response.CreatedAt));
        });

        app.MapGet("/api/chat/history", async (IMediator mediator, CancellationToken ct) =>
        {
            var response = await mediator.Send(new GetChatHistoryRequest(DefaultSessionId), ct);
            var messages = response.Messages.Select(ToDto).ToList();
            var markers = response.Markers.Select(m => new ClearMarkerDto(m.Id, m.CreatedAt)).ToList();
            return Results.Ok(new ChatHistoryDto(messages, markers));
        });

        return app;
    }

    private static MessageDto ToDto(Message m) => new(
        m.Id,
        m.SessionId,
        m.Role.ToString().ToLowerInvariant(),
        m.Content,
        m.ProposalsJson,
        m.Incomplete,
        m.CreatedAt);

    public sealed record SendMessagePayload(string Message);

    private sealed record ChatHistoryDto(
        IReadOnlyList<MessageDto> Messages,
        IReadOnlyList<ClearMarkerDto> Markers);

    private sealed record MessageDto(
        long Id,
        string SessionId,
        string Role,
        string Content,
        string? ProposalsJson,
        bool Incomplete,
        DateTimeOffset CreatedAt);

    private sealed record ClearMarkerDto(long Id, DateTimeOffset CreatedAt);
}
