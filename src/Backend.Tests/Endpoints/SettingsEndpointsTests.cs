using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Endpoints;

public sealed class SettingsEndpointsTests : IDisposable
{
    private readonly TestAppFactory _factory = new();

    [Fact]
    public async Task Get_ReturnsDefaultOllamaModel()
    {
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/api/settings/llm");

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<LlmSettingsDto>();

        body!.OllamaModel.Should().Be("gemma4:26b");
        body.SystemPrompt.Should().BeNull();
        body.DefaultSystemPrompt.Should().NotBeNull();
    }

    [Fact]
    public async Task Put_Valid_ReturnsOk_AndGetReflectsChange()
    {
        using var client = _factory.CreateClient();
        using var put = await client.PutAsJsonAsync("/api/settings/llm", new
        {
            ollamaModel = "mistral:7b",
            systemPrompt = (string?)null,
        });

        put.StatusCode.Should().Be(HttpStatusCode.OK);

        using var get = await client.GetAsync("/api/settings/llm");
        var body = await get.Content.ReadFromJsonAsync<LlmSettingsDto>();
        body!.OllamaModel.Should().Be("mistral:7b");
        body.SystemPrompt.Should().BeNull();
    }

    [Fact]
    public async Task Put_SystemPrompt_PersistsAndIsReturned()
    {
        using var client = _factory.CreateClient();
        using var put = await client.PutAsJsonAsync("/api/settings/llm", new
        {
            ollamaModel = "mistral:7b",
            systemPrompt = "Du bist ein hilfreicher Agent.",
        });

        put.StatusCode.Should().Be(HttpStatusCode.OK);

        using var get = await client.GetAsync("/api/settings/llm");
        var body = await get.Content.ReadFromJsonAsync<LlmSettingsDto>();
        body!.SystemPrompt.Should().Be("Du bist ein hilfreicher Agent.");
    }

    [Fact]
    public async Task Put_EmptySystemPrompt_ResetsToFallback()
    {
        using var client = _factory.CreateClient();
        await client.PutAsJsonAsync("/api/settings/llm", new
        {
            ollamaModel = "mistral:7b",
            systemPrompt = "something",
        });

        using var put = await client.PutAsJsonAsync("/api/settings/llm", new
        {
            ollamaModel = "mistral:7b",
            systemPrompt = "",
        });
        put.StatusCode.Should().Be(HttpStatusCode.OK);

        using var get = await client.GetAsync("/api/settings/llm");
        var body = await get.Content.ReadFromJsonAsync<LlmSettingsDto>();
        body!.SystemPrompt.Should().BeNull();
    }

    [Fact]
    public async Task Put_EmptyOllamaModel_Returns400()
    {
        using var client = _factory.CreateClient();
        using var put = await client.PutAsJsonAsync("/api/settings/llm", new
        {
            ollamaModel = "",
            systemPrompt = (string?)null,
        });

        put.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task PushoverSettings_PutThenGet_ReportsConfiguredWithoutLeakingSecrets()
    {
        using var client = _factory.CreateClient();

        using var put = await client.PutAsJsonAsync("/api/settings/pushover", new { token = "app-token", userKey = "user-key" });
        put.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var res = await client.GetAsync("/api/settings/pushover");
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadAsStringAsync();
        body.Should().Contain("\"hasToken\":true").And.Contain("\"hasUserKey\":true");
        body.Should().NotContain("app-token").And.NotContain("user-key");
    }

    [Fact]
    public async Task AgentSettings_CanBeSetAndReset_WithinBounds()
    {
        using var client = _factory.CreateClient();
        async Task<AgentSettingsDto> Get() => (await client.GetFromJsonAsync<AgentSettingsDto>("/api/settings/agent"))!;
        async Task<HttpStatusCode> Put(int? value) =>
            (await client.PutAsJsonAsync("/api/settings/agent", new { maxToolIterations = value })).StatusCode;

        (await Get()).Should().Be(new AgentSettingsDto(null, 15, 1, 50));

        (await Put(30)).Should().Be(HttpStatusCode.NoContent);
        (await Put(0)).Should().Be(HttpStatusCode.BadRequest);
        (await Put(51)).Should().Be(HttpStatusCode.BadRequest);
        (await Get()).MaxToolIterations.Should().Be(30);

        (await Put(null)).Should().Be(HttpStatusCode.NoContent);
        (await Get()).MaxToolIterations.Should().BeNull();
    }

    private sealed record AgentSettingsDto(int? MaxToolIterations, int Default, int Min, int Max);

    public void Dispose() => _factory.Dispose();

    private sealed record LlmSettingsDto(
        string OllamaModel,
        string? SystemPrompt,
        string DefaultSystemPrompt);
}
