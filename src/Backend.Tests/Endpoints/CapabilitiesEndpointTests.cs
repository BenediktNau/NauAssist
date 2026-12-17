using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Hosting;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Endpoints;

public sealed class CapabilitiesEndpointTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public CapabilitiesEndpointTests(TestAppFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Capabilities_DefaultsToWhatsAppDisabled()
    {
        var client = _factory.CreateClient();

        var res = await client.GetAsync("/api/capabilities");

        res.EnsureSuccessStatusCode();
        var dto = await res.Content.ReadFromJsonAsync<CapsDto>();
        dto!.WhatsApp.Should().BeFalse();
    }

    [Fact]
    public async Task Capabilities_ReflectsEnabledFlag()
    {
        var factory = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("AutonomousAgent:WhatsApp:Enabled", "true");
            builder.UseSetting("AutonomousAgent:WhatsApp:SidecarBaseUrl", "http://localhost:9");
            builder.UseSetting("AutonomousAgent:WhatsApp:SharedSecret", "test-shared-secret");
        });
        var client = factory.CreateClient();

        var res = await client.GetAsync("/api/capabilities");

        res.EnsureSuccessStatusCode();
        var dto = await res.Content.ReadFromJsonAsync<CapsDto>();
        dto!.WhatsApp.Should().BeTrue();
    }

    [Fact]
    public async Task Capabilities_DefaultsToWatchJobsDisabled()
    {
        var client = _factory.CreateClient();
        var dto = await (await client.GetAsync("/api/capabilities")).Content.ReadFromJsonAsync<CapsDto>();
        dto!.WatchJobs.Should().BeFalse();
    }

    [Fact]
    public async Task Capabilities_ReflectsWatchJobsFlag()
    {
        var factory = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("AutonomousAgent:WatchJobs:Enabled", "true");
            builder.UseSetting("AutonomousAgent:WatchJobs:TickSeconds", "3600");
        });
        var dto = await (await factory.CreateClient().GetAsync("/api/capabilities")).Content.ReadFromJsonAsync<CapsDto>();
        dto!.WatchJobs.Should().BeTrue();
    }

    private sealed record CapsDto(bool WhatsApp, bool WatchJobs);
}
