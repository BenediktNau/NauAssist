using NauAssist.Backend.Features.Settings;

namespace NauAssist.Backend.Endpoints;

/// <summary>Stand der Einrichtung des aktuellen Nutzers (Chat-Sperre, später der Assistent).</summary>
public static class SetupEndpoints
{
    public static void MapSetupEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/setup/status", async (IAppSettingsRepository settings, CancellationToken ct) =>
            Results.Ok(new SetupStatusDto(await settings.IsLlmConfiguredAsync(ct))));
    }

    private sealed record SetupStatusDto(bool LlmConfigured);
}
