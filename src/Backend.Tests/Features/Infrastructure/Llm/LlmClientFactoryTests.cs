using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Infrastructure.Llm.Ollama;
using NauAssist.Backend.Features.Settings;

namespace NauAssist.Backend.Tests.Features.Infrastructure.Llm;

public sealed class LlmClientFactoryTests
{
    [Fact]
    public async Task Create_BuildsOllamaClient_WithoutAuth()
    {
        var factory = NewFactory(new LlmSettings("gemma4:26b"));
        var (client, http) = await factory.CreateInternalForTestAsync();

        client.Should().BeOfType<OpenAICompatibleLlmClient>();
        http.BaseAddress!.AbsoluteUri.Should().Be("http://localhost:11434/v1/");
        http.DefaultRequestHeaders.Authorization.Should().BeNull();
    }

    [Fact]
    public async Task Create_WithApiKey_BuildsOllamaClient_WithBearer()
    {
        var factory = NewFactory(new LlmSettings("gemma4:26b"), ollamaApiKey: "tok-abc");
        var (client, http) = await factory.CreateInternalForTestAsync();

        client.Should().BeOfType<OpenAICompatibleLlmClient>();
        http.BaseAddress!.AbsoluteUri.Should().Be("http://localhost:11434/v1/");
        http.DefaultRequestHeaders.Authorization!.Scheme.Should().Be("Bearer");
        http.DefaultRequestHeaders.Authorization.Parameter.Should().Be("tok-abc");
    }

    [Fact]
    public async Task Create_NoSystemPromptInDb_UsesOptionsDefault()
    {
        var factory = NewFactory(
            new LlmSettings("gemma4:26b", null),
            optionsSystemPrompt: "from-options");

        var options = await factory.GetOptionsForTestAsync();

        options.SystemPrompt.Should().Be("from-options");
    }

    [Fact]
    public async Task Create_SystemPromptInDb_OverridesOptionsDefault()
    {
        var factory = NewFactory(
            new LlmSettings("gemma4:26b", "from-db"),
            optionsSystemPrompt: "from-options");

        var options = await factory.GetOptionsForTestAsync();

        options.SystemPrompt.Should().Be("from-db");
    }

    [Fact]
    public async Task Create_WhitespaceSystemPromptInDb_FallsBackToOptions()
    {
        var factory = NewFactory(
            new LlmSettings("gemma4:26b", "   "),
            optionsSystemPrompt: "from-options");

        var options = await factory.GetOptionsForTestAsync();

        options.SystemPrompt.Should().Be("from-options");
    }

    [Fact]
    public async Task Create_FremderHost_NutztGehaertetenClient()
    {
        var httpFactory = new TestHttpClientFactory();
        var factory = NewFactory(new LlmSettings("gpt-5"), httpFactory: httpFactory,
            host: "https://api.openai.com", trustedHost: "ollama.lan", authEnabled: true);

        await factory.CreateInternalForTestAsync();

        httpFactory.RequestedNames.Should().Equal(LlmHttp.GuardedClientName);
    }

    [Fact]
    public async Task Create_BetreiberHost_NutztVertrautenClient()
    {
        var httpFactory = new TestHttpClientFactory();
        var factory = NewFactory(new LlmSettings("gemma4:26b"), httpFactory: httpFactory,
            host: "http://ollama.lan:11434", trustedHost: "ollama.lan", authEnabled: true);

        await factory.CreateInternalForTestAsync();

        httpFactory.RequestedNames.Should().Equal(LlmHttp.TrustedClientName);
    }

    [Fact]
    public async Task OpenAI_OptionsOhneNumCtxUndTemperature()
    {
        var factory = NewFactory(new LlmSettings("gpt-5"), ollamaApiKey: "sk", provider: LlmProvider.OpenAI);
        var (_, http) = await factory.CreateInternalForTestAsync();
        var options = await factory.GetOptionsForTestAsync();

        http.BaseAddress!.AbsoluteUri.Should().Be("https://api.openai.com/v1/");
        options.NumCtx.Should().BeNull();
        options.Temperature.Should().BeNull();
    }

    [Fact]
    public async Task Anthropic_OptionsOhneNumCtxUndTemperature()
    {
        var factory = NewFactory(new LlmSettings("claude-sonnet-5-5"), ollamaApiKey: "sk-ant", provider: LlmProvider.Anthropic);
        var (_, http) = await factory.CreateInternalForTestAsync();
        var options = await factory.GetOptionsForTestAsync();

        http.BaseAddress!.AbsoluteUri.Should().Be("https://api.anthropic.com/v1/");
        options.NumCtx.Should().BeNull();
        options.Temperature.Should().BeNull();
    }

    [Fact]
    public async Task Ollama_OptionsMitNumCtxUndTemperature()
    {
        var options = await NewFactory(new LlmSettings("gemma4:26b")).GetOptionsForTestAsync();

        options.NumCtx.Should().Be(16384);
        options.Temperature.Should().Be(0.3);
    }

    [Fact]
    public async Task NichtEingerichtet_WirftLlmNotConfigured()
    {
        var factory = NewFactory(new LlmSettings("gemma4:26b"), configured: false);

        var act = () => factory.CreateAsync(CancellationToken.None);

        await act.Should().ThrowAsync<LlmNotConfiguredException>();
    }

    private static LlmClientFactory NewFactory(
        LlmSettings settings,
        string? ollamaApiKey = null,
        string? optionsSystemPrompt = "sys",
        TestHttpClientFactory? httpFactory = null,
        string host = "http://localhost:11434",
        string trustedHost = "localhost",
        LlmProvider provider = LlmProvider.Ollama,
        bool configured = true,
        bool authEnabled = false)
    {
        var ollama = Options.Create(new OllamaOptions
        {
            Model = "gemma4:26b",
            InitialTimeoutSeconds = 60,
            TokenTimeoutSeconds = 30,
            SystemPrompt = optionsSystemPrompt,
        });

        var repo = new FakeSettingsRepo(
            settings,
            new OllamaUserSettings(host, ollamaApiKey, 16384, 0.3, provider), configured);
        var loggerFactory = NullLoggerFactory.Instance;

        return new LlmClientFactory(httpFactory ?? new TestHttpClientFactory(), repo, ollama,
            Options.Create(new AuthOptions { Enabled = authEnabled }),
            Options.Create(new NetworkOptions { TrustedHosts = [trustedHost] }), loggerFactory);
    }

    private sealed class FakeSettingsRepo : IAppSettingsRepository
    {
        private LlmSettings _settings;
        private readonly OllamaUserSettings _ollama;
        private readonly bool _configured;
        public Task<bool> IsLlmConfiguredAsync(CancellationToken ct) => Task.FromResult(_configured);
        public FakeSettingsRepo(LlmSettings s, OllamaUserSettings ollama, bool configured)
        {
            _settings = s;
            _ollama = ollama;
            _configured = configured;
        }

        public Task<LlmSettings> GetLlmAsync(CancellationToken ct) => Task.FromResult(_settings);
        public Task SetLlmAsync(LlmSettings s, CancellationToken ct)
        {
            _settings = s; return Task.CompletedTask;
        }

        public Task<OllamaUserSettings> GetOllamaAsync(CancellationToken ct) =>
            Task.FromResult(_ollama);

        public async Task<string?> GetOwnOllamaApiKeyAsync(CancellationToken ct) => (await GetOllamaAsync(ct)).ApiKey;
        public Task SetOllamaAsync(OllamaUserSettings settings, CancellationToken ct) =>
            Task.CompletedTask;

        public Task<CalendarProviderKind> GetCalendarProviderAsync(CancellationToken ct) => Task.FromResult(CalendarProviderKind.Google);

        public Task SetCalendarProviderAsync(CalendarProviderKind kind, CancellationToken ct) => Task.CompletedTask;

        public Task<CalDavSettings?> GetCalDavAsync(CancellationToken ct) => Task.FromResult<CalDavSettings?>(null);

        public Task SetCalDavAsync(CalDavSettings settings, CancellationToken ct) => Task.CompletedTask;

        public Task<CalendarUserSettings> GetCalendarAsync(CancellationToken ct) =>
            throw new NotImplementedException();
        public Task SetCalendarAsync(CalendarUserSettings settings, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<GoogleCredentials?> GetGoogleCredentialsAsync(CancellationToken ct) =>
            throw new NotImplementedException();
        public Task SetGoogleCredentialsAsync(GoogleCredentials credentials, CancellationToken ct) =>
            throw new NotImplementedException();
        public Task<string> GetUserPersonaAsync(CancellationToken ct) => Task.FromResult(string.Empty);
        public Task SetUserPersonaAsync(string text, CancellationToken ct) => Task.CompletedTask;
        public Task<int?> GetMaxToolIterationsAsync(CancellationToken ct) => Task.FromResult<int?>(null);
        public Task SetMaxToolIterationsAsync(int? value, CancellationToken ct) => Task.CompletedTask;
        public Task<VapidSettings> GetVapidAsync(CancellationToken ct) =>
            Task.FromResult(new VapidSettings("", "", "mailto:test@example.org"));
        public Task SetVapidAsync(VapidSettings v, CancellationToken ct) => Task.CompletedTask;
        public Task<PushoverSettings> GetPushoverAsync(CancellationToken ct) =>
            Task.FromResult(new PushoverSettings("", ""));
        public Task SetPushoverAsync(PushoverSettings s, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class TestHttpClientFactory : IHttpClientFactory
    {
        public List<string> RequestedNames { get; } = [];
        public HttpClient CreateClient(string name)
        {
            RequestedNames.Add(name);
            return new HttpClient();
        }
    }
}
