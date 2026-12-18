using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm.Ollama;
using NauAssist.Backend.Features.Settings;

namespace NauAssist.Backend.Features.Infrastructure.Llm;

public interface ILlmClientFactory
{
    Task<ILlmClient> CreateAsync(CancellationToken ct);
}

public sealed class LlmClientFactory : ILlmClientFactory
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly IAppSettingsRepository _settings;
    private readonly OllamaOptions _ollamaDefaults;
    private readonly bool _authEnabled;
    private readonly NetworkOptions _network;
    private readonly ILoggerFactory _loggerFactory;

    public LlmClientFactory(
        IHttpClientFactory httpFactory,
        IAppSettingsRepository settings,
        IOptions<OllamaOptions> ollamaDefaults,
        IOptions<AuthOptions> auth,
        IOptions<NetworkOptions> network,
        ILoggerFactory loggerFactory)
    {
        _network = network.Value;
        _authEnabled = auth.Value.Enabled;
        _httpFactory = httpFactory;
        _settings = settings;
        _ollamaDefaults = ollamaDefaults.Value;
        _loggerFactory = loggerFactory;
    }

    public async Task<ILlmClient> CreateAsync(CancellationToken ct)
    {
        var built = await BuildAsync(ct);
        return built.Client;
    }

    internal async Task<(ILlmClient Client, HttpClient Http)> CreateInternalForTestAsync()
    {
        var built = await BuildAsync(CancellationToken.None);
        return (built.Client, built.Http);
    }

    internal async Task<OpenAICompatibleLlmOptions> GetOptionsForTestAsync()
    {
        var built = await BuildAsync(CancellationToken.None);
        built.Http.Dispose();
        return built.Options;
    }

    private async Task<(ILlmClient Client, HttpClient Http, OpenAICompatibleLlmOptions Options)> BuildAsync(
        CancellationToken ct)
    {
        if (!await _settings.IsLlmConfiguredAsync(ct)) throw new LlmNotConfiguredException();

        var s = await _settings.GetLlmAsync(ct);
        var ollamaUser = await _settings.GetOllamaAsync(ct);

        // Vom User eingetragene Hosts laufen über den SSRF-gehärteten Client.
        var preset = LlmProviderPresets.For(ollamaUser.Provider);
        var baseUrl = LlmProviderPresets.BaseUrlFor(ollamaUser.Provider, ollamaUser.Host);
        var http = _httpFactory.CreateClient(LlmHttp.ClientNameFor(baseUrl, _network, _authEnabled));
        http.BaseAddress = new Uri(baseUrl);

        if (!string.IsNullOrWhiteSpace(ollamaUser.ApiKey))
        {
            http.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", ollamaUser.ApiKey);
        }

        var systemPrompt = string.IsNullOrWhiteSpace(s.SystemPrompt)
            ? _ollamaDefaults.SystemPrompt
            : s.SystemPrompt;

        var options = new OpenAICompatibleLlmOptions(
            Model: s.OllamaModel,
            InitialTimeoutSeconds: _ollamaDefaults.InitialTimeoutSeconds,
            TokenTimeoutSeconds: _ollamaDefaults.TokenTimeoutSeconds,
            SystemPrompt: systemPrompt,
            Temperature: preset.SendTemperature ? ollamaUser.Temperature : null,
            NumCtx: preset.SendNumCtx ? ollamaUser.NumCtx : null);

        var logger = _loggerFactory.CreateLogger<OpenAICompatibleLlmClient>();
        return (new OpenAICompatibleLlmClient(http, options, logger), http, options);
    }

}
