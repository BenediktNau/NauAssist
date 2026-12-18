using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NauAssist.Backend.Endpoints;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Endpoints;

/// <summary>Ohne eigenes Sprachmodell ist alles LLM-Abhängige gesperrt (409), der Rest läuft.</summary>
public sealed class LlmNotConfiguredTests
{
    private static (HttpClient Client, IDisposable Owner) Create(bool configured)
    {
        var app = new TestAppFactory();
        var derived = app.WithWebHostBuilder(b => b.ConfigureTestServices(svc =>
            svc.AddScoped<IAppSettingsRepository>(_ => new FakeSettingsRepo { LlmConfigured = configured })));
        return (derived.CreateClient(), app);
    }

    [Fact]
    public async Task Chat_OhneModell_409OhneStream()
    {
        var (client, owner) = Create(configured: false);
        using var _ = owner;

        var res = await client.PostAsJsonAsync("/api/chat", new { message = "Hallo" });

        res.StatusCode.Should().Be(HttpStatusCode.Conflict);
        res.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("code").GetString().Should().Be("llm_not_configured");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SetupStatus_LiefertLlmConfigured(bool configured)
    {
        var (client, owner) = Create(configured);
        using var _ = owner;

        var status = await client.GetFromJsonAsync<JsonElement>("/api/setup/status");

        status.GetProperty("llmConfigured").GetBoolean().Should().Be(configured);
    }

    [Fact]
    public async Task Middleware_LlmNotConfiguredException_Wird409()
    {
        var ctx = new DefaultHttpContext();
        ctx.Response.Body = new MemoryStream();
        var middleware = new LlmNotConfiguredMiddleware(_ =>
            throw new InvalidOperationException("DI", new LlmNotConfiguredException()));

        await middleware.InvokeAsync(ctx);

        ctx.Response.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        ctx.Response.Body.Position = 0;
        using var doc = await JsonDocument.ParseAsync(ctx.Response.Body);
        doc.RootElement.GetProperty("code").GetString().Should().Be("llm_not_configured");
    }

    [Fact]
    public async Task Middleware_AndereException_WirdDurchgereicht()
    {
        var middleware = new LlmNotConfiguredMiddleware(_ => throw new InvalidOperationException("anders"));

        var act = () => middleware.InvokeAsync(new DefaultHttpContext());

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("anders");
    }
}
