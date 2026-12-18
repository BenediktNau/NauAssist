using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Endpoints;

/// <summary>
/// Verbindungstest: ein leeres Key-Feld nutzt den gespeicherten eigenen Key – aber nur für denselben
/// Anbieter (und bei Ollama denselben Host), damit ein Key nie an einen anderen Dienst geht.
/// </summary>
public sealed class LlmTestEndpointTests
{
    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"models":[{"name":"m1"}]}"""),
            });
        }
    }

    private static (HttpClient Client, RecordingHandler Recorder, IDisposable Owner) Create()
    {
        var recorder = new RecordingHandler();
        var app = new TestAppFactory();
        var derived = app.WithWebHostBuilder(b => b.ConfigureTestServices(svc =>
            svc.AddHttpClient(LlmHttp.TrustedClientName).ConfigurePrimaryHttpMessageHandler(() => recorder)));
        return (derived.CreateClient(), recorder, app);
    }

    [Fact]
    public async Task LlmTest_LeererKey_SendetGespeichertenKey()
    {
        var (client, recorder, owner) = Create();
        using var _ = owner;
        (await client.PutAsJsonAsync("/api/settings/ollama",
            new { provider = "ollama", host = "http://mein-ollama:11434", apiKey = "own-key", numCtx = 8192, temperature = 0.3 }))
            .EnsureSuccessStatusCode();

        var res = await client.PostAsJsonAsync("/api/settings/llm/test",
            new { provider = "ollama", host = "http://mein-ollama:11434", apiKey = "" });

        res.EnsureSuccessStatusCode();
        recorder.Requests.Should().ContainSingle();
        recorder.Requests[0].Headers.Authorization!.Parameter.Should().Be("own-key");
    }

    [Fact]
    public async Task LlmTest_AndererProvider_SendetKeinenGespeichertenKey()
    {
        var (client, recorder, owner) = Create();
        using var _ = owner;
        (await client.PutAsJsonAsync("/api/settings/ollama",
            new { provider = "openai", host = "", apiKey = "sk-openai", numCtx = 8192, temperature = 0.3 }))
            .EnsureSuccessStatusCode();

        var res = await client.PostAsJsonAsync("/api/settings/llm/test",
            new { provider = "ollama", host = "http://fremd:11434", apiKey = "" });

        res.EnsureSuccessStatusCode();
        recorder.Requests.Should().ContainSingle();
        recorder.Requests[0].Headers.Authorization.Should().BeNull();
    }

    [Fact]
    public async Task LlmTest_TrustedOllamaOhneKey_Abgelehnt()
    {
        var recorder = new RecordingHandler();
        using var app = new TestAppFactory();
        var client = app.WithWebHostBuilder(b => b.ConfigureTestServices(svc =>
        {
            svc.AddHttpClient(LlmHttp.TrustedClientName).ConfigurePrimaryHttpMessageHandler(() => recorder);
            svc.Configure<NauAssist.Backend.Features.Infrastructure.Auth.AuthOptions>(o => o.Enabled = true);
            svc.Configure<NetworkOptions>(o => o.TrustedHosts = ["ollama.lan"]);
        })).CreateClient();

        var res = await client.PostAsJsonAsync("/api/settings/llm/test",
            new { provider = "ollama", host = "http://ollama.lan:11434", apiKey = "" });

        var body = await res.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        body.GetProperty("ok").GetBoolean().Should().BeFalse();
        body.GetProperty("error").GetString().Should().Contain("API-Key");
        recorder.Requests.Should().BeEmpty("ohne Key wird ein Heimnetz-Server gar nicht erst angefragt");
    }

    [Fact]
    public async Task LlmTest_Anthropic_FragtModellListeMitAnthropicHeadern()
    {
        var (client, recorder, owner) = Create();
        using var _ = owner;

        var res = await client.PostAsJsonAsync("/api/settings/llm/test",
            new { provider = "anthropic", host = "", apiKey = "sk-ant" });

        res.EnsureSuccessStatusCode();
        var req = recorder.Requests.Should().ContainSingle().Subject;
        req.RequestUri!.AbsoluteUri.Should().Be("https://api.anthropic.com/v1/models");
        req.Headers.GetValues("x-api-key").Should().ContainSingle("sk-ant");
        req.Headers.GetValues("anthropic-version").Should().ContainSingle("2023-06-01");
    }
}
