using AwesomeAssertions;
using NauAssist.Backend.Features.Infrastructure.Llm;

namespace NauAssist.Backend.Tests.Features.Infrastructure.Llm;

/// <summary>
/// SSRF-Schutz für LLM-Hosts: nur Hosts auf <c>Network:TrustedHosts</c> (und Single-User ohne Auth)
/// dürfen ins interne Netz, jeder andere vom User eingetragene Host läuft über den gehärteten Client.
/// </summary>
public sealed class LlmHttpTests
{
    private static readonly NetworkOptions Lan = new() { TrustedHosts = ["ollama.lan"] };

    [Theory]
    [InlineData("HTTP://Ollama.LAN:11434/v1/", true)]
    [InlineData("http://ollama.lan", true)]
    [InlineData("http://evil.lan", false)]
    [InlineData("kein url", false)]
    [InlineData(null, false)]
    public void IsTrusted_VergleichtNurHostname(string? url, bool expected)
    {
        Lan.IsTrusted(url).Should().Be(expected);
    }

    [Fact]
    public void ClientNameFor_TrustedHost_Trusted() =>
        LlmHttp.ClientNameFor("http://ollama.lan:11434", Lan, authEnabled: true).Should().Be(LlmHttp.TrustedClientName);

    [Fact]
    public void ClientNameFor_FremderHost_Guarded() =>
        LlmHttp.ClientNameFor("http://192.168.1.5:11434", Lan, authEnabled: true).Should().Be(LlmHttp.GuardedClientName);

    [Fact]
    public void ClientNameFor_OhneAuth_ImmerTrusted() =>
        LlmHttp.ClientNameFor("http://192.168.1.5:11434", Lan, authEnabled: false).Should().Be(LlmHttp.TrustedClientName);

    [Fact]
    public async Task ReadModelNames_LiestModellnamen()
    {
        using var content = new StringContent("""{"models":[{"name":"gemma4:26b"},{"name":"qwen3:8b"}]}""");

        var names = await LlmHttp.ReadModelNamesAsync(content, maxBytes: 1024, CancellationToken.None);

        names.Should().Equal("gemma4:26b", "qwen3:8b");
    }

    [Fact]
    public async Task ReadModelNames_OpenAiFormat()
    {
        using var content = new StringContent("""{"object":"list","data":[{"id":"gpt-5"},{"id":"gpt-5-mini"}]}""");

        var names = await LlmHttp.ReadModelNamesAsync(content, maxBytes: 1024, CancellationToken.None);

        names.Should().Equal("gpt-5", "gpt-5-mini");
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
