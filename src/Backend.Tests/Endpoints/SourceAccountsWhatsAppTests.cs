using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NauAssist.Backend.Features.AutonomousAgent;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.WhatsApp;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Endpoints;

public sealed class SourceAccountsWhatsAppTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public SourceAccountsWhatsAppTests(TestAppFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Create_WhatsApp_MissingSessionId_Returns400()
    {
        var client = _factory.CreateClient();

        var res = await client.PostAsJsonAsync("/api/source-accounts/", new
        {
            kind = "whatsapp",
            displayName = "WA",
            credentials = new { phoneLabel = "+49" },
            allowlist = Array.Empty<string>(),
        });

        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Create_WhatsApp_FremdeSession_Returns400()
    {
        var client = _factory.CreateClient();

        // "sess-fremd" wurde nie von diesem User gepairt ⇒ darf nicht als Account angelegt werden.
        var res = await client.PostAsJsonAsync("/api/source-accounts/", new
        {
            kind = "whatsapp",
            displayName = "WA-Fremd",
            credentials = new { sessionId = "sess-fremd", phoneLabel = "+49" },
            allowlist = Array.Empty<string>(),
        });

        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Create_UnbekannteKind_Returns400()
    {
        var client = _factory.CreateClient();

        var res = await client.PostAsJsonAsync("/api/source-accounts/", new
        {
            kind = "irgendwas",
            displayName = "X",
            credentials = new { foo = "bar" },
        });

        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Create_WhatsApp_Valid_RedactsCredentialsWithoutSecrets()
    {
        var client = _factory.CreateClient();

        // Session gehört dem (Default-)User — so, wie es /whatsapp/start nach dem Pairing einträgt.
        using (var scope = _factory.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<WhatsAppSessionRepository>();
            (await sessions.ClaimAsync("sess-xyz", DateTimeOffset.UtcNow, CancellationToken.None)).Should().BeTrue();
        }

        var res = await client.PostAsJsonAsync("/api/source-accounts/", new
        {
            kind = "whatsapp",
            displayName = "WA-Privat",
            credentials = new { sessionId = "sess-xyz", phoneLabel = "+49 151" },
            allowlist = new[] { "chatA@s.whatsapp.net" },
        });

        res.StatusCode.Should().Be(HttpStatusCode.Created);
        var dto = await res.Content.ReadFromJsonAsync<AccountDto>();
        dto!.Kind.Should().Be("whatsapp");
        dto.Credentials["sessionId"].Should().Be("sess-xyz");
        dto.Credentials["phoneLabel"].Should().Be("+49 151");
        dto.Credentials.Should().NotContainKey("password");
        dto.Credentials.Should().NotContainKey("accessToken");
    }

    private static async Task<AccountDto> CreateAccountAsync(WebApplicationFactory<Program> factory, HttpClient client, string sessionId)
    {
        using (var scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<WhatsAppSessionRepository>()
                .ClaimAsync(sessionId, DateTimeOffset.UtcNow, CancellationToken.None);
        }
        var res = await client.PostAsJsonAsync("/api/source-accounts/", new
        {
            kind = "whatsapp",
            displayName = sessionId,
            credentials = new { sessionId },
            allDirectChats = true,
            blocklist = new[] { "49111@s.whatsapp.net" },
        });
        res.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await res.Content.ReadFromJsonAsync<AccountDto>())!;
    }

    [Fact]
    public async Task ChatScope_IsStored_AndOnlyChangesWhenSent()
    {
        var client = _factory.CreateClient();
        var created = await CreateAccountAsync(_factory, client, "sess-scope");
        created.AllDirectChats.Should().BeTrue();
        created.Allowlist.Should().BeEmpty();
        created.Blocklist.Should().Equal("49111@s.whatsapp.net");

        async Task<AccountDto> Patch(object body) =>
            (await (await client.PatchAsJsonAsync($"/api/source-accounts/{created.Id}", body)).Content.ReadFromJsonAsync<AccountDto>())!;

        var disabled = await Patch(new { enabled = false });
        disabled.AllDirectChats.Should().BeTrue();
        disabled.Blocklist.Should().Equal("49111@s.whatsapp.net");

        var changed = await Patch(new { allDirectChats = false, blocklist = Array.Empty<string>() });
        changed.AllDirectChats.Should().BeFalse();
        changed.Blocklist.Should().BeEmpty();
    }

    [Fact]
    public async Task SendingAReply_UsesTheAccountTheMessageCameFrom()
    {
        var sender = new RecordingSender();
        using var factory = new TestAppFactory();
        using var app = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<ISourceSender>();
            s.AddSingleton<ISourceSender>(sender);
        }));
        var client = app.CreateClient();
        await CreateAccountAsync(app, client, "sess-first");
        var second = await CreateAccountAsync(app, client, "sess-second");

        long id;
        using (var scope = app.Services.CreateScope())
        {
            id = (await scope.ServiceProvider.GetRequiredService<SuggestionRepository>().InsertAsync(
                "whatsapp", "49222@s.whatsapp.net", "meeting", null, null, null, [], "Passt!",
                new Dictionary<string, string> { [WhatsAppObserver.AccountIdKey] = second.Id.ToString() },
                DateTimeOffset.UtcNow, CancellationToken.None)).Id;
        }

        var res = await client.PostAsJsonAsync($"/api/suggestions/{id}/send", new { text = "Passt!" });

        res.StatusCode.Should().Be(HttpStatusCode.OK);
        sender.AccountId.Should().Be(second.Id);
    }

    private sealed class RecordingSender : ISourceSender
    {
        public string Source => "whatsapp";
        public long? AccountId { get; private set; }

        public Task SendAsync(SourceAccount account, string targetRef, string body,
            IReadOnlyDictionary<string, string>? metadata, CancellationToken ct)
        {
            AccountId = account.Id;
            return Task.CompletedTask;
        }
    }

    private sealed record AccountDto(
        long Id,
        string Kind,
        string DisplayName,
        Dictionary<string, string?> Credentials,
        string[] Allowlist,
        bool Enabled,
        bool AllDirectChats,
        string[] Blocklist);
}
