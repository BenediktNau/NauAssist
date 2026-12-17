using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using NauAssist.Backend.Endpoints;
using NauAssist.Backend.Features.Infrastructure.Persistence;
using NauAssist.Backend.Features.Infrastructure.Security;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Endpoints;

public sealed class SecurityHardeningTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public SecurityHardeningTests(TestAppFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Antworten_TragenSecurityHeader()
    {
        var res = await _factory.CreateClient().GetAsync("/health");

        res.Headers.GetValues("X-Content-Type-Options").Should().ContainSingle("nosniff");
        res.Headers.GetValues("X-Frame-Options").Should().ContainSingle("DENY");
        res.Headers.GetValues("Content-Security-Policy").Single().Should().Contain("frame-ancestors 'none'");
        res.Headers.Contains("Referrer-Policy").Should().BeTrue();
    }

    [Fact]
    public async Task Chat_ZuLangeNachricht_Returns400()
    {
        var res = await _factory.CreateClient().PostAsJsonAsync("/api/chat", new
        {
            message = new string('x', ChatEndpoints.MaxMessageChars + 1),
        });

        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("http://push.example.com/abc")]        // kein https
    [InlineData("https://push.example.com:8443/abc")]  // Nicht-Standard-Port
    [InlineData("nicht-mal-eine-url")]
    public async Task PushSubscribe_UngueltigerEndpoint_Returns400(string endpoint)
    {
        var res = await _factory.CreateClient().PostAsJsonAsync("/api/push/subscribe", new
        {
            endpoint,
            keys = new { p256dh = "k", auth = "a" },
        });

        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task OllamaApiKey_LiegtVerschluesseltInDerDb()
    {
        var client = _factory.CreateClient();

        var res = await client.PutAsJsonAsync("/api/settings/ollama", new
        {
            host = "http://localhost:11434",
            apiKey = "super-geheimer-key",
            numCtx = 8192,
            temperature = 0.2,
        });
        res.EnsureSuccessStatusCode();

        using var conn = _factory.Services.GetRequiredService<AppDb>().OpenConnection();
        var raw = conn.QuerySingle<string>("SELECT value FROM app_settings WHERE key = 'ollama.api_key';");
        raw.Should().StartWith(SecretProtector.Prefix);
        raw.Should().NotContain("super-geheimer-key");
    }
}
