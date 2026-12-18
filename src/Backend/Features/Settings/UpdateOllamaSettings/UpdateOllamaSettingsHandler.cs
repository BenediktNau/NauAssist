using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using Mediator;

namespace NauAssist.Backend.Features.Settings.UpdateOllamaSettings;

public sealed class UpdateOllamaSettingsHandler
    : IRequestHandler<UpdateOllamaSettingsRequest, UpdateOllamaSettingsResult>
{
    private readonly IAppSettingsRepository _settings;
    private readonly NetworkOptions _network;
    private readonly bool _authEnabled;

    public UpdateOllamaSettingsHandler(
        IAppSettingsRepository settings,
        IOptions<NetworkOptions>? network = null,
        IOptions<AuthOptions>? auth = null)
    {
        _settings = settings;
        _network = network?.Value ?? new NetworkOptions();
        _authEnabled = auth?.Value.Enabled ?? false;
    }

    public async ValueTask<UpdateOllamaSettingsResult> Handle(
        UpdateOllamaSettingsRequest request,
        CancellationToken ct)
    {
        if (!LlmProviderPresets.TryParse(request.Provider, out var provider))
        {
            return new UpdateOllamaSettingsResult(false, "Unbekannter Anbieter.");
        }

        var preset = LlmProviderPresets.For(provider);
        var host = preset.FixedBaseUrl ?? request.Host;

        if (preset.FixedBaseUrl is null &&
            (!Uri.TryCreate(host, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https")))
        {
            return new UpdateOllamaSettingsResult(false,
                "Host muss eine absolute http(s)-URL sein.");
        }

        if (request.NumCtx <= 0 || request.NumCtx > 1_000_000)
        {
            return new UpdateOllamaSettingsResult(false,
                "NumCtx muss zwischen 1 und 1.000.000 liegen.");
        }

        if (request.Temperature < 0.0 || request.Temperature > 2.0)
        {
            return new UpdateOllamaSettingsResult(false,
                "Temperature muss zwischen 0.0 und 2.0 liegen.");
        }

        // null = "unverändert": der eigene Key bleibt nur beim selben Anbieter erhalten – ein
        // OpenAI-Key geht so nie an einen Ollama-Host (und umgekehrt).
        var current = await _settings.GetOllamaAsync(ct);
        string? newKey = request.ApiKey switch
        {
            null => current.Provider == provider ? await _settings.GetOwnOllamaApiKeyAsync(ct) : null,
            ""   => null,
            _    => request.ApiKey,
        };

        if (string.IsNullOrEmpty(newKey))
        {
            if (preset.KeyRequired)
            {
                return new UpdateOllamaSettingsResult(false, "Für diesen Anbieter ist ein API-Key nötig.");
            }

            // Vertrauenswürdige Hosts (Heimnetz) nur mit eigenem Key – sonst könnte jeder ein offenes
            // Ollama des Betreibers über die Vertrauensliste mitbenutzen.
            if (_authEnabled && _network.IsTrusted(host))
            {
                return new UpdateOllamaSettingsResult(false, "Für diesen Server ist ein API-Key nötig.");
            }
        }

        await _settings.SetOllamaAsync(
            new OllamaUserSettings(host, newKey, request.NumCtx, request.Temperature, provider),
            ct);

        // Anbieterwechsel: das alte Modell passt nicht zum neuen Anbieter ⇒ leeren. Bis der Nutzer
        // ein neues Modell wählt, gilt er als nicht eingerichtet (Chat gesperrt statt Fehler).
        if (current.Provider != provider)
        {
            var llm = await _settings.GetLlmAsync(ct);
            await _settings.SetLlmAsync(llm with { OllamaModel = "" }, ct);
        }

        return new UpdateOllamaSettingsResult(true, null);
    }
}
