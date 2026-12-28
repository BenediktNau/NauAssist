using NauAssist.Backend.Features.Notifications;
using System.Text.Json;
using Mediator;
using Microsoft.Extensions.Logging;
using NauAssist.Backend.Features.Agent;
using NauAssist.Backend.Features.Infrastructure.Audit;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Infrastructure.Security;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Features.Settings.GetCalendarSettings;
using NauAssist.Backend.Features.Settings.GetLlmSettings;
using NauAssist.Backend.Features.Settings.GetOllamaSettings;
using NauAssist.Backend.Features.Settings.UpdateCalendarSettings;
using NauAssist.Backend.Features.Settings.UpdateLlmSettings;
using NauAssist.Backend.Features.Settings.UpdateOllamaSettings;

namespace NauAssist.Backend.Endpoints;

public static class SettingsEndpoints
{
    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/settings/llm", async (
            IMediator mediator,
            CancellationToken ct) =>
        {
            var response = await mediator.Send(new GetLlmSettingsRequest(), ct);
            return Results.Ok(new LlmSettingsDto(
                response.OllamaModel,
                response.SystemPrompt,
                response.DefaultSystemPrompt));
        });

        app.MapPut("/api/settings/llm", async (
            UpdateLlmSettingsPayload payload,
            IMediator mediator,
            AuditLogRepository audit,
            Func<DateTimeOffset> clock,
            ILogger<UpdateLlmSettingsResult> logger,
            CancellationToken ct) =>
        {
            var request = new UpdateLlmSettingsRequest(
                payload.OllamaModel ?? "",
                payload.SystemPrompt);

            var result = await mediator.Send(request, ct);

            if (!result.Ok)
            {
                return Results.BadRequest(new { error = result.Error });
            }

            var auditArgs = JsonSerializer.Serialize(new
            {
                ollamaModel = payload.OllamaModel,
                systemPromptAction = string.IsNullOrWhiteSpace(payload.SystemPrompt) ? "reset" : "set",
            });

            await audit.AppendAsync(
                new AuditEntry(
                    Id: 0,
                    TriggeringMessageId: null,
                    ToolName: "settings.llm.update",
                    ToolArgsJson: auditArgs,
                    ResultJson: "{\"ok\":true}",
                    ProviderEventId: null,
                    CreatedAt: clock()),
                ct);

            logger.LogInformation("LLM-Settings aktualisiert: {Args}", auditArgs);

            return Results.Ok(new { ok = true });
        }); // pro User: jeder wählt sein eigenes Modell/Prompt

        app.MapGet("/api/settings/ollama", async (IMediator mediator, CancellationToken ct) =>
        {
            var r = await mediator.Send(new GetOllamaSettingsRequest(), ct);
            return Results.Ok(new OllamaSettingsDto(r.Host, r.HasApiKey, r.NumCtx, r.Temperature, r.Provider, r.Configured));
        });

        app.MapPut("/api/settings/ollama", async (
            UpdateOllamaSettingsPayload payload,
            IMediator mediator,
            AuditLogRepository audit,
            Func<DateTimeOffset> clock,
            CancellationToken ct) =>
        {
            var request = new UpdateOllamaSettingsRequest(
                Host: payload.Host ?? "",
                ApiKey: payload.ApiKey,
                NumCtx: payload.NumCtx,
                Temperature: payload.Temperature,
                Provider: payload.Provider ?? "ollama");

            var result = await mediator.Send(request, ct);
            if (!result.Ok) return Results.BadRequest(new { error = result.Error });

            var args = JsonSerializer.Serialize(new
            {
                provider = payload.Provider ?? "ollama",
                host = payload.Host,
                numCtx = payload.NumCtx,
                temperature = payload.Temperature,
                apiKeyAction = payload.ApiKey switch { null => "unchanged", "" => "cleared", _ => "set" },
            });
            await audit.AppendAsync(
                new AuditEntry(0, null, "settings.ollama.update", args, "{\"ok\":true}", null, clock()),
                ct);

            return Results.Ok(new { ok = true });
        }); // pro User: eigener Anbieter/Host/Key, kein Rückgriff auf den Betreiber

        app.MapPost("/api/settings/llm/test", async (
            TestLlmPayload payload,
            IHttpClientFactory httpFactory,
            IAppSettingsRepository settings,
            IOptions<AuthOptions> auth,
            IOptions<NetworkOptions> network,
            ILogger<TestLlmPayload> logger,
            CancellationToken ct) =>
        {
            if (!LlmProviderPresets.TryParse(payload.Provider ?? "ollama", out var provider))
            {
                return Results.Ok(new TestLlmResult(false, null, "Unbekannter Anbieter."));
            }

            var preset = LlmProviderPresets.For(provider);
            var host = preset.FixedBaseUrl ?? payload.Host ?? "";
            if (!Uri.TryCreate(host, UriKind.Absolute, out var uri) ||
                (uri.Scheme != "http" && uri.Scheme != "https"))
            {
                return Results.Ok(new TestLlmResult(false, null, "Host muss absolute http(s)-URL sein."));
            }

            // Leeres Key-Feld = gespeicherten eigenen Key nutzen, aber nur für denselben Anbieter
            // (und bei Ollama denselben Host). So geht ein Key nie an einen anderen Dienst.
            var apiKey = payload.ApiKey;
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                var stored = await settings.GetOllamaAsync(ct);
                var sameTarget = stored.Provider == provider &&
                    (preset.FixedBaseUrl is not null ||
                     string.Equals(stored.Host.Trim().TrimEnd('/'), host.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
                apiKey = sameTarget ? await settings.GetOwnOllamaApiKeyAsync(ct) : null;
            }

            // Wie beim Speichern: ein Ollama im Heimnetz (TrustedHosts) nur mit eigenem Key.
            if (provider == LlmProvider.Ollama && string.IsNullOrWhiteSpace(apiKey) &&
                auth.Value.Enabled && network.Value.IsTrusted(host))
            {
                return Results.Ok(new TestLlmResult(false, null, "Für diesen Server ist ein API-Key nötig."));
            }

            // Ollama: native Modell-Liste; OpenAI/Anthropic: /v1/models.
            var modelsUrl = preset.FixedBaseUrl is not null
                ? new Uri(new Uri(preset.FixedBaseUrl), "models")
                : new Uri(new Uri(host.TrimEnd('/') + "/"), "api/tags");

            // Wie im Chat: nur vertrauenswürdige Hosts dürfen ins interne Netz, sonst SSRF-Schutz.
            var http = httpFactory.CreateClient(
                LlmHttp.ClientNameFor(modelsUrl.AbsoluteUri, network.Value, auth.Value.Enabled));
            http.Timeout = TimeSpan.FromSeconds(5);
            var req = new HttpRequestMessage(HttpMethod.Get, modelsUrl);
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
                if (provider == LlmProvider.Anthropic)
                {
                    req.Headers.Add("x-api-key", apiKey);
                }
            }
            if (provider == LlmProvider.Anthropic)
            {
                req.Headers.Add("anthropic-version", "2023-06-01");
            }

            try
            {
                // Nur Header abwarten, Body begrenzt lesen (Host ist vom User gewählt).
                using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!res.IsSuccessStatusCode)
                {
                    return Results.Ok(new TestLlmResult(false, null, $"HTTP {(int)res.StatusCode}"));
                }

                var models = await LlmHttp.ReadModelNamesAsync(res.Content, LlmHttp.MaxTagsResponseBytes, ct);
                return Results.Ok(new TestLlmResult(true, models, null));
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "LLM-Verbindungstest gegen {Host} fehlgeschlagen.", uri.GetLeftPart(UriPartial.Authority));
                return Results.Ok(new TestLlmResult(false, null, SafeError.Describe(ex)));
            }
        }); // fremde Hosts laufen über den SSRF-gehärteten Client (LlmHttp)

        app.MapGet("/api/settings/calendar", async (IMediator mediator, CancellationToken ct) =>
        {
            var r = await mediator.Send(new GetCalendarSettingsRequest(), ct);
            return Results.Ok(new CalendarSettingsDto(
                r.CalendarId, r.WorkingHoursStart, r.WorkingHoursEnd,
                r.DefaultDurationMinutes, r.SearchHorizonDays,
                r.HasGoogleCredentials, r.IsConnected,
                r.Provider, r.CalDavUrl, r.CalDavUsername));
        });

        app.MapPut("/api/settings/calendar", async (
            UpdateCalendarSettingsPayload payload,
            IMediator mediator,
            AuditLogRepository audit,
            Func<DateTimeOffset> clock,
            HttpContext http,
            CancellationToken ct) =>
        {
            // Der Google-OAuth-Client ist instanzweit (und ein Wechsel trennt die
            // Kalender-Verbindung ALLER User) ⇒ nur Admins. Die übrigen Felder sind user-scoped.
            if ((payload.GoogleClientId is not null || payload.GoogleClientSecret is not null)
                && !AdminAccess.IsAdmin(http))
            {
                return AdminAccess.Forbidden();
            }

            var result = await mediator.Send(new UpdateCalendarSettingsRequest(
                CalendarId: payload.CalendarId ?? "",
                WorkingHoursStart: payload.WorkingHoursStart ?? "",
                WorkingHoursEnd: payload.WorkingHoursEnd ?? "",
                DefaultDurationMinutes: payload.DefaultDurationMinutes,
                SearchHorizonDays: payload.SearchHorizonDays,
                GoogleClientId: payload.GoogleClientId,
                GoogleClientSecret: payload.GoogleClientSecret), ct);

            if (!result.Ok) return Results.BadRequest(new { error = result.Error });

            var args = JsonSerializer.Serialize(new
            {
                calendarId = payload.CalendarId,
                workingHoursStart = payload.WorkingHoursStart,
                workingHoursEnd = payload.WorkingHoursEnd,
                clientIdAction = payload.GoogleClientId switch
                {
                    null => "unchanged", "" => "cleared", _ => "set",
                },
                clientSecretAction = payload.GoogleClientSecret switch
                {
                    null => "unchanged", "" => "cleared", _ => "set",
                },
            });
            await audit.AppendAsync(
                new AuditEntry(0, null, "settings.calendar.update", args, "{\"ok\":true}", null, clock()),
                ct);

            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/settings/persona", async (
            IAppSettingsRepository repo,
            CancellationToken ct) =>
        {
            var text = await repo.GetUserPersonaAsync(ct);
            return Results.Ok(new PersonaDto(text, AppSettingsRepository.UserPersonaMaxLength));
        });

        app.MapDelete("/api/settings/persona", async (
            IAppSettingsRepository repo,
            AuditLogRepository audit,
            Func<DateTimeOffset> clock,
            CancellationToken ct) =>
        {
            await repo.SetUserPersonaAsync(string.Empty, ct);
            await audit.AppendAsync(
                new AuditEntry(0, null, "settings.persona.reset", "{}", "{\"ok\":true}", null, clock()),
                ct);
            return Results.NoContent();
        });

        app.MapGet("/api/settings/agent", async (
            IAppSettingsRepository repo, IOptions<AgentOptions> options, CancellationToken ct) =>
            Results.Ok(new AgentSettingsDto(
                await repo.GetMaxToolIterationsAsync(ct),
                options.Value.MaxToolIterations,
                AgentOptions.MinToolIterations,
                AgentOptions.MaxAllowedToolIterations)));

        // pro User; null = Vorgabe des Servers.
        app.MapPut("/api/settings/agent", async (
            UpdateAgentSettingsPayload payload,
            IAppSettingsRepository repo,
            AuditLogRepository audit,
            Func<DateTimeOffset> clock,
            CancellationToken ct) =>
        {
            if (payload.MaxToolIterations is < AgentOptions.MinToolIterations or > AgentOptions.MaxAllowedToolIterations)
            {
                return Results.BadRequest(new
                {
                    error = $"Erlaubt sind {AgentOptions.MinToolIterations} bis {AgentOptions.MaxAllowedToolIterations} Schritte.",
                });
            }
            await repo.SetMaxToolIterationsAsync(payload.MaxToolIterations, ct);
            await audit.AppendAsync(new AuditEntry(
                0, null, "settings.agent.update", JsonSerializer.Serialize(payload), "{\"ok\":true}", null, clock()), ct);
            return Results.NoContent();
        });

        app.MapGet("/api/settings/notifications", async (NotificationPreferencesRepository repo, CancellationToken ct) =>
            Results.Ok(await repo.GetAsync(ct)));

        app.MapPut("/api/settings/notifications", async (
            NotificationPreferences payload, NotificationPreferencesRepository repo, CancellationToken ct) =>
        {
            if (!payload.IsValid) return Results.BadRequest(new { error = "Diese Auswahl gibt es nicht." });
            await repo.SetAsync(payload, ct);
            return Results.NoContent();
        });

        app.MapGet("/api/settings/pushover", async (IAppSettingsRepository repo, CancellationToken ct) =>
        {
            var s = await repo.GetPushoverAsync(ct);
            // Secrets nie zurückgeben — nur, ob sie gesetzt sind.
            return Results.Ok(new PushoverSettingsDto(
                HasToken: !string.IsNullOrWhiteSpace(s.Token),
                HasUserKey: !string.IsNullOrWhiteSpace(s.UserKey)));
        });

        app.MapPut("/api/settings/pushover", async (
            UpdatePushoverPayload payload,
            IAppSettingsRepository repo,
            AuditLogRepository audit,
            Func<DateTimeOffset> clock,
            CancellationToken ct) =>
        {
            var next = new PushoverSettings(
                Token: payload.Token?.Trim() ?? "",
                UserKey: payload.UserKey?.Trim() ?? "");
            await repo.SetPushoverAsync(next, ct);
            await audit.AppendAsync(new AuditEntry(
                0, null, "settings.pushover.update",
                JsonSerializer.Serialize(new { hasToken = next.Token.Length > 0, hasUserKey = next.UserKey.Length > 0 }),
                "{\"ok\":true}", null, clock()), ct);
            return Results.NoContent();
        });

        return app;
    }

    private sealed record PersonaDto(string Text, int MaxLength);

    private sealed record AgentSettingsDto(int? MaxToolIterations, int Default, int Min, int Max);

    private sealed record UpdateAgentSettingsPayload(int? MaxToolIterations);

    public sealed record UpdateLlmSettingsPayload(string? OllamaModel, string? SystemPrompt);

    private sealed record LlmSettingsDto(
        string OllamaModel,
        string? SystemPrompt,
        string DefaultSystemPrompt);

    public sealed record UpdateOllamaSettingsPayload(
        string? Host,
        string? ApiKey,
        int NumCtx,
        double Temperature,
        string? Provider = null);

    private sealed record OllamaSettingsDto(
        string Host,
        bool HasApiKey,
        int NumCtx,
        double Temperature,
        string Provider,
        bool Configured);

    public sealed record TestLlmPayload(string? Provider, string? Host, string? ApiKey);
    private sealed record TestLlmResult(bool Ok, string[]? Models, string? Error);

    public sealed record UpdateCalendarSettingsPayload(
        string? CalendarId,
        string? WorkingHoursStart,
        string? WorkingHoursEnd,
        int DefaultDurationMinutes,
        int SearchHorizonDays,
        string? GoogleClientId,
        string? GoogleClientSecret);

    private sealed record CalendarSettingsDto(
        string CalendarId,
        string WorkingHoursStart,
        string WorkingHoursEnd,
        int DefaultDurationMinutes,
        int SearchHorizonDays,
        bool HasGoogleCredentials,
        bool IsConnected,
        string Provider,
        string? CalDavUrl,
        string? CalDavUsername);

    public sealed record UpdatePushoverPayload(string? Token, string? UserKey);
    private sealed record PushoverSettingsDto(bool HasToken, bool HasUserKey);
}
