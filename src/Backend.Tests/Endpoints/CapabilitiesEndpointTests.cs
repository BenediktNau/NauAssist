using Microsoft.Extensions.DependencyInjection;
using NauAssist.Backend.Features.Agent;
using NauAssist.Backend.Features.Mail;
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

    [Fact]
    public async Task Capabilities_DefaultsToMailDisabled_AndRegistersNoMailTools()
    {
        var dto = await (await _factory.CreateClient().GetAsync("/api/capabilities")).Content.ReadFromJsonAsync<CapsDto>();
        dto!.Mail.Should().BeFalse();

        using var scope = _factory.Services.CreateScope();
        scope.ServiceProvider.GetServices<ITool>().Select(t => t.Name).Should().NotContain("search_mail");
    }

    [Fact]
    public async Task Capabilities_ReflectsMailFlag_AndRegistersMailTools()
    {
        var factory = _factory.WithWebHostBuilder(builder =>
            builder.UseSetting("AutonomousAgent:Mail:Enabled", "true"));
        var dto = await (await factory.CreateClient().GetAsync("/api/capabilities")).Content.ReadFromJsonAsync<CapsDto>();
        dto!.Mail.Should().BeTrue();

        using var scope = factory.Services.CreateScope();
        var tools = scope.ServiceProvider.GetServices<ITool>().Select(t => t.Name).ToList();
        tools.Should().Contain([
            "list_unanswered_mails", "search_mail", "read_mail", "list_mail_folders", "move_mail",
            "dismiss_mail_reminder", "propose_mail_deletion", "execute_mail_deletion", "restore_mail",
            "show_newsletters",
        ]);
        scope.ServiceProvider.GetRequiredService<MailAssistant>().Should().NotBeNull();
    }

    [Fact]
    public void ChatSearchTool_IsRegistered_OnlyWithAChatSource()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetServices<ITool>().Select(t => t.Name).Should().NotContain("search_chats");
        }

        var factory = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("AutonomousAgent:WhatsApp:Enabled", "true");
            builder.UseSetting("AutonomousAgent:WhatsApp:SidecarBaseUrl", "http://localhost:1");
            builder.UseSetting("AutonomousAgent:WhatsApp:SharedSecret", "test");
        });
        using var withWhatsApp = factory.Services.CreateScope();
        withWhatsApp.ServiceProvider.GetServices<ITool>().Select(t => t.Name).Should().Contain("search_chats");
    }

    private sealed record CapsDto(bool WhatsApp, bool WatchJobs, bool Mail);
}
