using System.Net;
using System.Text;
using AwesomeAssertions;
using NauAssist.Backend.Features.AutonomousAgent.Sources.WhatsApp;

namespace NauAssist.Backend.Tests.Features.AutonomousAgent;

public class WhatsAppSidecarClientTests
{
    private sealed class Stub(HttpStatusCode status, string body) : HttpMessageHandler, IHttpClientFactory
    {
        public string? Url { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Url = request.RequestUri!.AbsolutePath;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false) { BaseAddress = new Uri("http://wa/") };
    }

    [Fact]
    public async Task PairingCode_ReturnsCode()
    {
        var stub = new Stub(HttpStatusCode.OK, """{"code":"ABCD1234","phone":"4915123456789"}""");
        var result = await new WhatsAppSidecarClient(stub).RequestPairingCodeAsync("s1", "0151 23456789", CancellationToken.None);
        result.Should().Be(new WhatsAppPairingCode("ABCD1234", "4915123456789"));
        stub.Url.Should().Be("/sessions/s1/pairing-code");
    }

    [Fact]
    public async Task PairingCode_PassesReasonOn_ButThrowsOnOtherErrors()
    {
        var refused = new WhatsAppSidecarClient(new Stub(HttpStatusCode.UnprocessableEntity, """{"error":"refused"}"""));
        (await refused.RequestPairingCodeAsync("s1", "1", CancellationToken.None)).Error.Should().Be("refused");

        var broken = new WhatsAppSidecarClient(new Stub(HttpStatusCode.Unauthorized, "{}"));
        await FluentActions.Awaiting(() => broken.RequestPairingCodeAsync("s1", "1", CancellationToken.None))
            .Should().ThrowAsync<HttpRequestException>();
    }
}
