using AwesomeAssertions;
using NauAssist.Backend.Features.Infrastructure.Llm;

namespace NauAssist.Backend.Tests.Features.Infrastructure.Llm;

/// <summary>
/// SSRF-Schutz für LLM-Hosts: nur der Betreiber-Host (und Single-User ohne Auth) darf ins
/// interne Netz, jeder vom User eingetragene Host läuft über den gehärteten Client.
/// </summary>
public sealed class LlmHttpTests
{
    [Theory]
    [InlineData("http://ollama.lan:11434", "http://ollama.lan:11434", true, LlmHttp.TrustedClientName)]
    [InlineData("http://ollama.lan:11434/", "http://OLLAMA.lan:11434", true, LlmHttp.TrustedClientName)]
    [InlineData("http://192.168.1.5:11434", "http://ollama.lan:11434", true, LlmHttp.GuardedClientName)]
    [InlineData("https://api.openai.com/v1", "http://ollama.lan:11434", true, LlmHttp.GuardedClientName)]
    [InlineData("http://192.168.1.5:11434", null, true, LlmHttp.GuardedClientName)]
    [InlineData("http://192.168.1.5:11434", "http://ollama.lan:11434", false, LlmHttp.TrustedClientName)]
    public void ClientNameFor_NurBetreiberHostOderSingleUserIstVertraut(
        string host, string? operatorHost, bool authEnabled, string expected)
    {
        LlmHttp.ClientNameFor(host, operatorHost, authEnabled).Should().Be(expected);
    }

    [Fact]
    public async Task ReadModelNames_LiestModellnamen()
    {
        using var content = new StringContent("""{"models":[{"name":"gemma4:26b"},{"name":"qwen3:8b"}]}""");

        var names = await LlmHttp.ReadModelNamesAsync(content, maxBytes: 1024, CancellationToken.None);

        names.Should().Equal("gemma4:26b", "qwen3:8b");
    }

    [Fact]
    public async Task ReadModelNames_ZuGrosseAntwort_WirdAbgebrochen()
    {
        using var content = new StringContent("{\"models\":[{\"name\":\"" + new string('x', 5000) + "\"}]}");

        var act = () => LlmHttp.ReadModelNamesAsync(content, maxBytes: 1024, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidDataException>();
    }
}

public sealed class LlmHttpGuardedClientTests : IClassFixture<NauAssist.Backend.Tests.Helpers.TestAppFactory>
{
    private readonly NauAssist.Backend.Tests.Helpers.TestAppFactory _factory;
    public LlmHttpGuardedClientTests(NauAssist.Backend.Tests.Helpers.TestAppFactory factory) => _factory = factory;

    [Fact]
    public async Task GehaerteterClient_BlocktInterneAdresse()
    {
        var httpFactory = (IHttpClientFactory)_factory.Services.GetService(typeof(IHttpClientFactory))!;
        using var http = httpFactory.CreateClient(LlmHttp.GuardedClientName);

        var act = () => http.GetAsync("http://127.0.0.1:11434/api/tags");

        (await act.Should().ThrowAsync<HttpRequestException>()).WithMessage("*SSRF*");
    }
}
