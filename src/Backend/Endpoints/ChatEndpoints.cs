using NauAssist.Backend.Features.Settings;
using Mediator;
using NauAssist.Backend.Features.Chat;
using NauAssist.Backend.Features.Chat.ChatHistory;
using NauAssist.Backend.Features.Chat.ClearSession;
using NauAssist.Backend.Features.Chat.Runs;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;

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
            IAppSettingsRepository settings,
            ChatRunRegistry runs,
            IUserContext user,
            ChatStreamOptions streamOptions,
            HttpContext ctx,
            CancellationToken ct) =>
        {
            // Vor dem SSE-Stream prüfen: ohne eigenes Modell gibt es keinen Chat (und nie das des Betreibers).
            if (!await settings.IsLlmConfiguredAsync(ct))
            {
                await LlmNotConfiguredMiddleware.WriteAsync(ctx.Response, ct);
                return;
            }

            var images = DecodeImages(payload.Images);
            if (images is null)
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                await ctx.Response.WriteAsJsonAsync(new { error = "images_invalid", maxCount = MaxImages, maxBytes = ImageFormat.MaxBytes }, ct);
                return;
            }

            var message = payload.Message ?? "";
            if (string.IsNullOrWhiteSpace(message) && images.Count == 0)
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                await ctx.Response.WriteAsJsonAsync(new { error = "message_required" }, ct);
                return;
            }
            if (message.Length > MaxMessageChars)
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                await ctx.Response.WriteAsJsonAsync(new { error = "message_too_long", maxLength = MaxMessageChars }, ct);
                return;
            }

            if (payload.RunId is not null && !IsValidRunId(payload.RunId))
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                await ctx.Response.WriteAsJsonAsync(new { error = "run_id_invalid" }, ct);
                return;
            }

            var run = runs.TryStart(user.UserId, message, payload.RunId, payload.View, payload.DraftAccountId, images);
            if (run is null)
            {
                ctx.Response.StatusCode = StatusCodes.Status409Conflict;
                await ctx.Response.WriteAsJsonAsync(new { code = "run_active" }, ct);
                return;
            }

            await StreamRunAsync(ctx, run, streamOptions.Heartbeat, ct);
        }).RequireRateLimiting(LlmRateLimitPolicy);

        // Wiederverbinden: laufenden oder gerade beendeten Lauf (erneut) streamen.
        // activeOnly: beim Öffnen der App nur einen noch laufenden Lauf zeigen — ein
        // beendeter steht schon im Verlauf und würde sonst doppelt erscheinen.
        // runId: nach einem Abbruch nur genau den eigenen Lauf wieder aufnehmen — kam die
        // Nachricht nie an, darf kein älterer Lauf an ihrer Stelle abgespielt werden.
        app.MapGet("/api/chat/stream", async (
            bool? activeOnly,
            string? runId,
            ChatRunRegistry runs,
            IUserContext user,
            ChatStreamOptions streamOptions,
            HttpContext ctx,
            CancellationToken ct) =>
        {
            var run = runs.Get(user.UserId);
            if (run is null
                || (activeOnly == true && run.IsCompleted)
                || (runId is not null && run.Id != runId))
            {
                ctx.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }
            await StreamRunAsync(ctx, run, streamOptions.Heartbeat, ct);
        });

        // runId: ein verspäteter Stopp für einen früheren Lauf darf den neuen nicht treffen.
        app.MapPost("/api/chat/cancel", (string? runId, ChatRunRegistry runs, IUserContext user) =>
            runs.Cancel(user.UserId, runId) ? Results.NoContent() : Results.NotFound());

        app.MapPost("/api/chat/clear", async (IMediator mediator, CancellationToken ct) =>
        {
            var response = await mediator.Send(new ClearSessionRequest(DefaultSessionId), ct);
            return Results.Ok(new ClearMarkerDto(response.Id, response.CreatedAt));
        });

        app.MapGet("/api/chat/images/{id:long}", async (long id, MessageRepository messages, HttpContext ctx, CancellationToken ct) =>
        {
            if (await messages.GetImageAsync(id, ct) is not { } image) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "private, max-age=86400";
            return Results.File(image.Data, image.ContentType);
        });

        app.MapGet("/api/chat/history", async (IMediator mediator, MessageRepository repository, CancellationToken ct) =>
        {
            var response = await mediator.Send(new GetChatHistoryRequest(DefaultSessionId), ct);
            var images = await repository.GetImageIdsAsync(response.Messages.Select(m => m.Id).ToList(), ct);
            var messages = response.Messages.Select(m => ToDto(m, images[m.Id])).ToList();
            var markers = response.Markers.Select(m => new ClearMarkerDto(m.Id, m.CreatedAt)).ToList();
            return Results.Ok(new ChatHistoryDto(messages, markers));
        });

        return app;
    }

    /// <summary>
    /// Streamt einen Lauf als SSE: erst alles Bisherige, dann live. Bei Stille ein Ping.
    /// Trennt der Client, endet nur das Abo — der Lauf selbst arbeitet weiter.
    /// </summary>
    private static async Task StreamRunAsync(HttpContext ctx, ChatRun run, TimeSpan heartbeat, CancellationToken ct)
    {
        ctx.Response.Headers.ContentType = "text/event-stream";
        ctx.Response.Headers.CacheControl = "no-cache";
        ctx.Response.Headers["X-Accel-Buffering"] = "no";
        ctx.Response.Headers["X-Chat-Run"] = run.Id; // Client merkt sich den Lauf fürs Wiederverbinden
        var writer = new SseWriter(ctx.Response.Body);

        using var subscription = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var events = run.SubscribeAsync(subscription.Token).GetAsyncEnumerator(subscription.Token);
        Task<bool>? pending = null;
        Task? beat = null;
        try
        {
            await ctx.Response.StartAsync(ct);
            while (true)
            {
                pending ??= events.MoveNextAsync().AsTask();
                // Eine Wartezeit je Ping-Takt (nicht eine pro Token): pingt höchstens alle Heartbeat.
                beat ??= Task.Delay(heartbeat, subscription.Token);
                var winner = await Task.WhenAny(pending, beat);
                if (winner == pending)
                {
                    var hasNext = await pending;
                    pending = null;
                    if (!hasNext) break;
                    await writer.WriteAsync(events.Current, ct);
                }
                else
                {
                    beat = null;
                    ct.ThrowIfCancellationRequested();
                    await writer.WriteAsync(new SsePing(), ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Client hat getrennt — der Lauf läuft weiter.
        }
        catch (IOException)
        {
            // Abrupter Verbindungsabbruch beim Schreiben — der Lauf läuft weiter.
        }
        finally
        {
            subscription.Cancel();
            if (pending is not null)
            {
                try { await pending; } catch { /* Abo endet ohnehin */ }
            }
            await events.DisposeAsync();
        }
    }

    private static MessageDto ToDto(Message m, IEnumerable<long> imageIds) => new(
        m.Id,
        m.SessionId,
        m.Role.ToString().ToLowerInvariant(),
        m.Content,
        m.ProposalsJson,
        m.Incomplete,
        m.CreatedAt,
        imageIds.ToList());

    /// <summary>RunId: vom Client vergeben, damit er nach einem Abbruch genau diesen Lauf wiederfindet.</summary>
    /// <remarks>Images: Fotos als Base64 (JPEG, PNG, WebP). DraftAccountId: Postfach für einen Mail-Entwurf; gesetzt, wenn der Client Entwürfe öffnen kann.</remarks>
    public sealed record SendMessagePayload(
        string? Message, string? RunId = null, ChatViewContext? View = null, long? DraftAccountId = null,
        IReadOnlyList<string>? Images = null);

    /// <summary>Fotos je Nachricht.</summary>
    public const int MaxImages = 4;

    /// <summary>Base64-Fotos prüfen und dekodieren; null, wenn eins davon nicht in Ordnung ist.</summary>
    private static List<LlmImage>? DecodeImages(IReadOnlyList<string>? encoded)
    {
        if (encoded is null) return [];
        if (encoded.Count > MaxImages) return null;

        var images = new List<LlmImage>();
        foreach (var base64 in encoded)
        {
            if (base64 is null || base64.Length > ImageFormat.MaxBytes / 3 * 4 + 4) return null;
            var data = new byte[base64.Length / 4 * 3 + 3];
            if (!Convert.TryFromBase64String(base64, data, out var length)) return null;
            if (ImageFormat.Detect(data.AsSpan(0, length)) is not { } contentType) return null;
            images.Add(new LlmImage(contentType, data[..length]));
        }
        return images;
    }

    private const int MaxRunIdChars = 64;

    /// <summary>Lauf-ID geht als Header zurück: nur Buchstaben, Ziffern, '-' und '_'.</summary>
    private static bool IsValidRunId(string runId) =>
        runId.Length is > 0 and <= MaxRunIdChars
        && runId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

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
        DateTimeOffset CreatedAt,
        IReadOnlyList<long> ImageIds);

    private sealed record ClearMarkerDto(long Id, DateTimeOffset CreatedAt);
}

/// <summary>Takt der Lebenszeichen im Chat-Stream (Tests setzen ihn kürzer).</summary>
public sealed class ChatStreamOptions
{
    public TimeSpan Heartbeat { get; init; } = TimeSpan.FromSeconds(15);
}
