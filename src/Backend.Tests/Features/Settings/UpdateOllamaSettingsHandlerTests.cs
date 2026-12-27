using AwesomeAssertions;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Features.Settings.UpdateOllamaSettings;

namespace NauAssist.Backend.Tests.Features.Settings;

public sealed class UpdateOllamaSettingsHandlerTests
{
    [Fact]
    public async Task Handle_InvalidHostUri_ReturnsError()
    {
        var repo = new InMemoryRepo();
        var handler = new UpdateOllamaSettingsHandler(repo);

        var r = await handler.Handle(
            new UpdateOllamaSettingsRequest("not a url", null, 16384, 0.3),
            CancellationToken.None);

        r.Ok.Should().BeFalse();
        r.Error.Should().Contain("Host");
    }

    [Fact]
    public async Task Handle_NegativeNumCtx_ReturnsError()
    {
        var handler = new UpdateOllamaSettingsHandler(new InMemoryRepo());

        var r = await handler.Handle(
            new UpdateOllamaSettingsRequest("http://localhost:11434", null, -1, 0.3),
            CancellationToken.None);

        r.Ok.Should().BeFalse();
        r.Error.Should().Contain("NumCtx");
    }

    [Fact]
    public async Task Handle_TemperatureOutOfRange_ReturnsError()
    {
        var handler = new UpdateOllamaSettingsHandler(new InMemoryRepo());

        var r = await handler.Handle(
            new UpdateOllamaSettingsRequest("http://h", null, 8192, 5.0),
            CancellationToken.None);

        r.Ok.Should().BeFalse();
        r.Error.Should().Contain("Temperature");
    }

    [Fact]
    public async Task Handle_NullApiKey_DoesNotOverwriteExistingKey()
    {
        var repo = new InMemoryRepo();
        await repo.SetOllamaAsync(
            new OllamaUserSettings("http://h", "kept", 8192, 0.3),
            CancellationToken.None);
        var handler = new UpdateOllamaSettingsHandler(repo);

        var r = await handler.Handle(
            new UpdateOllamaSettingsRequest("http://h2", ApiKey: null, NumCtx: 4096, Temperature: 0.5),
            CancellationToken.None);

        r.Ok.Should().BeTrue();
        repo.Current.ApiKey.Should().Be("kept");
        repo.Current.Host.Should().Be("http://h2");
    }

    [Fact]
    public async Task Handle_EmptyApiKey_ClearsKey()
    {
        var repo = new InMemoryRepo();
        await repo.SetOllamaAsync(
            new OllamaUserSettings("http://h", "to-delete", 8192, 0.3),
            CancellationToken.None);
        var handler = new UpdateOllamaSettingsHandler(repo);

        var r = await handler.Handle(
            new UpdateOllamaSettingsRequest("http://h", ApiKey: "", NumCtx: 8192, Temperature: 0.3),
            CancellationToken.None);

        r.Ok.Should().BeTrue();
        repo.Current.ApiKey.Should().BeNull();
    }

    [Fact]
    public async Task Handle_ValidUpdate_Persists()
    {
        var repo = new InMemoryRepo();
        var handler = new UpdateOllamaSettingsHandler(repo);

        var r = await handler.Handle(
            new UpdateOllamaSettingsRequest("https://ollama.lan", "key123", 8192, 0.7),
            CancellationToken.None);

        r.Ok.Should().BeTrue();
        repo.Current.Host.Should().Be("https://ollama.lan");
        repo.Current.ApiKey.Should().Be("key123");
        repo.Current.NumCtx.Should().Be(8192);
        repo.Current.Temperature.Should().Be(0.7);
    }

    private static UpdateOllamaSettingsHandler Handler(InMemoryRepo repo, bool authEnabled = true) =>
        new(repo,
            Options.Create(new NetworkOptions { TrustedHosts = ["ollama.lan"] }),
            Options.Create(new AuthOptions { Enabled = authEnabled }));

    [Fact]
    public async Task OpenAI_HostWirdIgnoriert_FesteUrlGespeichert()
    {
        var repo = new InMemoryRepo();
        var r = await Handler(repo).Handle(
            new UpdateOllamaSettingsRequest("http://irgendwas", "sk", 16384, 0.3, "openai"), CancellationToken.None);

        r.Ok.Should().BeTrue();
        repo.Current.Provider.Should().Be(LlmProvider.OpenAI);
        repo.Current.Host.Should().Be("https://api.openai.com/v1/");
    }

    [Fact]
    public async Task OpenAI_OhneKey_Fehler()
    {
        var r = await Handler(new InMemoryRepo()).Handle(
            new UpdateOllamaSettingsRequest("", null, 16384, 0.3, "openai"), CancellationToken.None);

        r.Ok.Should().BeFalse();
        r.Error.Should().Contain("API-Key");
    }

    [Fact]
    public async Task Anthropic_MitKey_Ok()
    {
        var repo = new InMemoryRepo();
        var r = await Handler(repo).Handle(
            new UpdateOllamaSettingsRequest("", "sk-ant", 16384, 0.3, "anthropic"), CancellationToken.None);

        r.Ok.Should().BeTrue();
        repo.Current.Provider.Should().Be(LlmProvider.Anthropic);
        repo.Current.ApiKey.Should().Be("sk-ant");
    }

    [Fact]
    public async Task Ollama_TrustedHostOhneKey_Fehler()
    {
        var r = await Handler(new InMemoryRepo()).Handle(
            new UpdateOllamaSettingsRequest("http://ollama.lan:11434", "", 16384, 0.3, "ollama"), CancellationToken.None);

        r.Ok.Should().BeFalse();
        r.Error.Should().Contain("API-Key");
    }

    [Fact]
    public async Task Ollama_FremderHostOhneKey_Ok()
    {
        var r = await Handler(new InMemoryRepo()).Handle(
            new UpdateOllamaSettingsRequest("http://alice-home:11434", "", 16384, 0.3, "ollama"), CancellationToken.None);

        r.Ok.Should().BeTrue();
    }

    [Fact]
    public async Task ProviderWechsel_KeyNull_AlterKeyWirdNichtUebernommen()
    {
        var repo = new InMemoryRepo();
        await repo.SetOllamaAsync(new OllamaUserSettings("https://api.openai.com/v1/", "sk-openai", 16384, 0.3, LlmProvider.OpenAI),
            CancellationToken.None);

        var r = await Handler(repo).Handle(
            new UpdateOllamaSettingsRequest("http://alice-home:11434", null, 16384, 0.3, "ollama"), CancellationToken.None);

        r.Ok.Should().BeTrue();
        repo.Current.ApiKey.Should().BeNull("der OpenAI-Key darf nicht an den neuen Ollama-Host gehen");
    }

    [Fact]
    public async Task UnbekannterProvider_Fehler()
    {
        var r = await Handler(new InMemoryRepo()).Handle(
            new UpdateOllamaSettingsRequest("http://h", null, 16384, 0.3, "gemini"), CancellationToken.None);

        r.Ok.Should().BeFalse();
        r.Error.Should().Be("Unbekannter Anbieter.");
    }

    private sealed class InMemoryRepo : IAppSettingsRepository
    {
        public OllamaUserSettings Current { get; private set; } =
            new("http://localhost:11434", null, 16384, 0.3);

        public Task<bool> IsLlmConfiguredAsync(CancellationToken ct) => Task.FromResult(true);

        public Task<OllamaUserSettings> GetOllamaAsync(CancellationToken ct) =>
            Task.FromResult(Current);

        public async Task<string?> GetOwnOllamaApiKeyAsync(CancellationToken ct) => (await GetOllamaAsync(ct)).ApiKey;
        public Task SetOllamaAsync(OllamaUserSettings s, CancellationToken ct)
        {
            Current = s;
            return Task.CompletedTask;
        }

        // Unused stubs:
        public Task<LlmSettings> GetLlmAsync(CancellationToken ct) =>
            Task.FromResult(new LlmSettings("gemma4:26b"));
        public Task SetLlmAsync(LlmSettings s, CancellationToken ct) => Task.CompletedTask;
        public Task<CalendarProviderKind> GetCalendarProviderAsync(CancellationToken ct) => Task.FromResult(CalendarProviderKind.Google);
        public Task SetCalendarProviderAsync(CalendarProviderKind kind, CancellationToken ct) => Task.CompletedTask;
        public Task<CalDavSettings?> GetCalDavAsync(CancellationToken ct) => Task.FromResult<CalDavSettings?>(null);
        public Task SetCalDavAsync(CalDavSettings settings, CancellationToken ct) => Task.CompletedTask;
        public Task<CalendarUserSettings> GetCalendarAsync(CancellationToken ct) =>
            Task.FromResult(new CalendarUserSettings("primary", new(9, 0), new(18, 0), 60, 14));
        public Task SetCalendarAsync(CalendarUserSettings s, CancellationToken ct) =>
            Task.CompletedTask;
        public Task<GoogleCredentials?> GetGoogleCredentialsAsync(CancellationToken ct) =>
            Task.FromResult<GoogleCredentials?>(null);
        public Task SetGoogleCredentialsAsync(GoogleCredentials c, CancellationToken ct) =>
            Task.CompletedTask;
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
}
