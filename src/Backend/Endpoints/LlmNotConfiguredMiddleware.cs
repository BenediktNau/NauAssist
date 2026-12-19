using NauAssist.Backend.Features.Infrastructure.Llm;

namespace NauAssist.Backend.Endpoints;

/// <summary>
/// Bildet <see cref="LlmNotConfiguredException"/> (auch verschachtelt, z. B. aus der DI-Auflösung von
/// <c>ILlmClient</c>) auf HTTP 409 <c>{"code":"llm_not_configured"}</c> ab – für alle Endpoints.
/// </summary>
public sealed class LlmNotConfiguredMiddleware
{
    public const string Code = "llm_not_configured";
    private readonly RequestDelegate _next;

    public LlmNotConfiguredMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex) when (IsNotConfigured(ex) && !context.Response.HasStarted)
        {
            await WriteAsync(context.Response, context.RequestAborted);
        }
    }

    public static Task WriteAsync(HttpResponse response, CancellationToken ct)
    {
        response.Clear();
        response.StatusCode = StatusCodes.Status409Conflict;
        return response.WriteAsJsonAsync(new { code = Code }, ct);
    }

    private static bool IsNotConfigured(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is LlmNotConfiguredException) return true;
        }
        return false;
    }
}
