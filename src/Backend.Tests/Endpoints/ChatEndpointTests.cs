using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NauAssist.Backend.Features.Calendar;
using NauAssist.Backend.Endpoints;
using NauAssist.Backend.Features.Chat;
using NauAssist.Backend.Features.Chat.Runs;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Endpoints;

public sealed class ChatEndpointTests : IDisposable
{
    private readonly TestAppFactory _factory = new();
    private readonly FakeLlmClient _fakeLlm = new();
    private readonly FakeCalendarProvider _fakeCal = new();

    private WebApplicationFactory<Program> Build() =>
        _factory.WithWebHostBuilder(b => b.ConfigureServices(svc =>
        {
            svc.AddSingleton<ILlmClient>(_fakeLlm);
            svc.AddSingleton<ICalendarProvider>(_fakeCal);
            svc.AddSingleton(new ChatStreamOptions { Heartbeat = TimeSpan.FromMilliseconds(100) });
        }));

    [Fact]
    public async Task PostChat_ResponseIsTextEventStream()
    {
        _fakeLlm.QueueResponse(new TextDeltaChunk("Hallo"));

        using var client = Build().CreateClient();
        using var response = await client.PostAsJsonAsync("/api/chat", new { message = "Hi" });

        response.EnsureSuccessStatusCode();
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
    }

    [Fact]
    public async Task PostChat_StreamsTokensFollowedByDone()
    {
        _fakeLlm.QueueResponse(new TextDeltaChunk("Hallo "), new TextDeltaChunk("Welt"));

        using var client = Build().CreateClient();
        using var response = await client.PostAsJsonAsync("/api/chat", new { message = "Hi" });
        response.EnsureSuccessStatusCode();

        var stream = await response.Content.ReadAsStreamAsync();
        var events = await SseTestConsumer.ConsumeAsync(stream, CancellationToken.None);

        events.Select(e => e.Event).Should().ContainInOrder("token", "token", "done");

        // Auf langsamen Maschinen kommt vor dem ersten Token schon ein Ping.
        var firstToken = JsonSerializer.Deserialize<JsonElement>(events.First(e => e.Event == "token").Data);
        firstToken.GetProperty("text").GetString().Should().Be("Hallo ");
    }

    private static readonly string Jpeg = Convert.ToBase64String([0xFF, 0xD8, 0xFF, 1, 2]);

    [Fact]
    public async Task PostChat_WithPhoto_ReachesLlm_StaysForFollowUp_AndIsInHistory()
    {
        _fakeLlm.QueueResponse(new TextDeltaChunk("Käse fehlt."));
        _fakeLlm.QueueResponse(new TextDeltaChunk("Nein."));
        using var client = Build().CreateClient();

        foreach (var body in new object[] { new { message = "", images = new[] { Jpeg } }, new { message = "Sicher?" } })
        {
            using var response = await client.PostAsJsonAsync("/api/chat", body);
            response.EnsureSuccessStatusCode();
            var events = await SseTestConsumer.ConsumeAsync(await response.Content.ReadAsStreamAsync(), CancellationToken.None);
            events.Last().Event.Should().Be("done");
        }

        _fakeLlm.CapturedCalls.Should().HaveCount(2);
        foreach (var call in _fakeLlm.CapturedCalls)
        {
            var photo = call.Messages.Single(m => m.Images is not null);
            photo.Role.Should().Be("user");
            photo.Images!.Single().ContentType.Should().Be("image/jpeg");
        }

        var history = await client.GetFromJsonAsync<JsonElement>("/api/chat/history");
        var messages = history.GetProperty("messages").EnumerateArray().ToList();
        messages[1].GetProperty("imageIds").GetArrayLength().Should().Be(0);
        var id = messages[0].GetProperty("imageIds")[0].GetInt64();
        using var image = await client.GetAsync($"/api/chat/images/{id}");
        image.Content.Headers.ContentType!.MediaType.Should().Be("image/jpeg");
        Convert.ToBase64String(await image.Content.ReadAsByteArrayAsync()).Should().Be(Jpeg);
        (await client.GetAsync($"/api/chat/images/{id + 1}")).StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ExpiredPhotos_AreDeletedOnStartup_WithoutAnyMessage()
    {
        var app = Build();
        using var scope = app.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<MessageRepository>();
        var image = new LlmImage("image/jpeg", [1]);
        async Task<long> Add(DateTimeOffset at) => (await repo.AddAsync(
            new Message(0, "s", MessageRole.User, "", null, false, at), CancellationToken.None, [image])).Id;
        var old = await Add(DateTimeOffset.UtcNow.AddDays(-3));
        var fresh = await Add(DateTimeOffset.UtcNow);

        using var cleanup = ActivatorUtilities.CreateInstance<ChatPhotoCleanup>(app.Services);
        await cleanup.StartAsync(CancellationToken.None);
        ILookup<long, long> ids;
        var deadline = DateTime.UtcNow + Timeout;
        do
        {
            await Task.Delay(20);
            ids = await repo.GetImageIdsAsync([old, fresh], CancellationToken.None);
        }
        while (ids[old].Any() && DateTime.UtcNow < deadline);
        await cleanup.StopAsync(CancellationToken.None);

        ids[old].Should().BeEmpty();
        ids[fresh].Should().HaveCount(1);
    }

    [Fact]
    public async Task PostChat_RejectsWhatIsNotAPhoto_OrTooMany()
    {
        using var client = Build().CreateClient();
        foreach (var images in new[] { ["kein base64"], [Convert.ToBase64String("<svg/>"u8)], Enumerable.Repeat(Jpeg, 5).ToArray() })
        {
            using var response = await client.PostAsJsonAsync("/api/chat", new { message = "Hi", images });
            response.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
        }
    }

    [Fact]
    public async Task GetHistory_ReturnsPersistedMessages()
    {
        _fakeLlm.QueueResponse(new TextDeltaChunk("Hi back."));

        using var client = Build().CreateClient();

        using var postResponse = await client.PostAsJsonAsync("/api/chat", new { message = "Hi" });
        postResponse.EnsureSuccessStatusCode();
        await postResponse.Content.ReadAsStringAsync(); // SSE-Stream zu Ende lesen

        using var historyResponse = await client.GetAsync("/api/chat/history");
        historyResponse.EnsureSuccessStatusCode();
        var history = await historyResponse.Content.ReadFromJsonAsync<HistoryDto>();

        history!.Messages.Should().HaveCount(2);
        history.Messages[0].Role.Should().Be("user");
        history.Messages[0].Content.Should().Be("Hi");
        history.Messages[1].Role.Should().Be("assistant");
        history.Messages[1].Content.Should().Be("Hi back.");
    }

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static async Task<HistoryDto> HistoryAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<HistoryDto>("/api/chat/history"))!;

    private static async Task<HttpResponseMessage> PostChatHeadersAsync(HttpClient client, string message, string? runId = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/chat")
        {
            Content = JsonContent.Create(new { message, runId }),
        };
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    [Fact]
    public async Task PostChat_ClientDisconnects_RunContinuesAndPersists()
    {
        var gate = new TaskCompletionSource();
        _fakeLlm.QueueResponse(new TextDeltaChunk("Ich prüfe "), new GateChunk(gate.Task), new TextDeltaChunk("fertig"));

        var app = Build();
        using var client = app.CreateClient();
        using (var response = await PostChatHeadersAsync(client, "Hi"))
        {
            response.EnsureSuccessStatusCode();
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
            using var readCts = new CancellationTokenSource(Timeout);
            while (true)
            {
                var line = await reader.ReadLineAsync(readCts.Token);
                line.Should().NotBeNull("vor dem ersten Token darf der Stream nicht enden");
                if (line!.StartsWith("event: token", StringComparison.Ordinal)) break;
            }
        } // Verbindung weg, bevor das LLM fertig ist.

        gate.SetResult();
        var run = app.Services.GetRequiredService<ChatRunRegistry>().Get(DefaultUser.Id)!;
        await run.Completion.WaitAsync(Timeout);

        var history = await HistoryAsync(client);
        history.Messages.Last().Content.Should().Be("Ich prüfe fertig");
        history.Messages.Last().Incomplete.Should().BeFalse();
    }

    [Fact]
    public async Task GetStream_NoRun_Returns204()
    {
        using var client = Build().CreateClient();
        using var response = await client.GetAsync("/api/chat/stream");
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task GetStream_ActiveOnly_SkipsFinishedRun()
    {
        _fakeLlm.QueueResponse(new TextDeltaChunk("x"));

        using var client = Build().CreateClient();
        using (var post = await client.PostAsJsonAsync("/api/chat", new { message = "Hi" }))
        {
            await post.Content.ReadAsStringAsync();
        }

        using var activeOnly = await client.GetAsync("/api/chat/stream?activeOnly=true");
        activeOnly.StatusCode.Should().Be(System.Net.HttpStatusCode.NoContent);

        using var any = await client.GetAsync("/api/chat/stream");
        any.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetStream_WithRunId_OnlyMatchesThatRun()
    {
        _fakeLlm.QueueResponse(new TextDeltaChunk("x"));

        using var client = Build().CreateClient();
        using (var post = await client.PostAsJsonAsync("/api/chat", new { message = "Hi", runId = "run-a" }))
        {
            await post.Content.ReadAsStringAsync();
        }

        // Nachricht B kam nie an: Wiederverbinden mit B darf nicht Lauf A abspielen.
        using var other = await client.GetAsync("/api/chat/stream?runId=run-b");
        other.StatusCode.Should().Be(System.Net.HttpStatusCode.NoContent);

        using var same = await client.GetAsync("/api/chat/stream?runId=run-a");
        same.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        same.Headers.GetValues("X-Chat-Run").Should().Equal("run-a");
    }

    [Fact]
    public async Task PostChat_RunIdWithInvalidChars_Returns400_AndStartsNoRun()
    {
        using var client = Build().CreateClient();
        using var response = await client.PostAsJsonAsync("/api/chat", new { message = "Hi", runId = "a\nb" });

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
        using var stream = await client.GetAsync("/api/chat/stream");
        stream.StatusCode.Should().Be(System.Net.HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task PostCancel_WithOtherRunId_DoesNotCancel()
    {
        var gate = new TaskCompletionSource();
        _fakeLlm.QueueResponse(new GateChunk(gate.Task), new TextDeltaChunk("x"));

        var app = Build();
        using var client = app.CreateClient();
        using var first = await PostChatHeadersAsync(client, "Hi", runId: "run-b");

        // Verspäteter Stopp für einen früheren Lauf darf den neuen nicht treffen.
        using var stale = await client.PostAsync("/api/chat/cancel?runId=run-a", null);
        stale.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);

        gate.SetResult();
        var run = app.Services.GetRequiredService<ChatRunRegistry>().Get(DefaultUser.Id)!;
        var events = await SseTestConsumer.ConsumeAsync(await first.Content.ReadAsStreamAsync(), CancellationToken.None)
            .WaitAsync(Timeout);
        events.Last().Event.Should().Be("done");
    }

    [Fact]
    public async Task PostChat_WhileActive_Returns409RunActive()
    {
        var gate = new TaskCompletionSource();
        _fakeLlm.QueueResponse(new GateChunk(gate.Task), new TextDeltaChunk("x"));

        var app = Build();
        using var client = app.CreateClient();
        using var first = await PostChatHeadersAsync(client, "Hi");

        using var second = await client.PostAsJsonAsync("/api/chat", new { message = "Noch was" });
        second.StatusCode.Should().Be(System.Net.HttpStatusCode.Conflict);
        (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("run_active");

        gate.SetResult();
        await app.Services.GetRequiredService<ChatRunRegistry>().Get(DefaultUser.Id)!.Completion.WaitAsync(Timeout);
    }

    [Fact]
    public async Task GetStream_DuringRun_ReplaysTokensAndSendsPings()
    {
        var gate = new TaskCompletionSource();
        _fakeLlm.QueueResponse(new TextDeltaChunk("A"), new GateChunk(gate.Task), new TextDeltaChunk("B"));

        var app = Build();
        using var client = app.CreateClient();
        using var first = await PostChatHeadersAsync(client, "Hi");
        var run = app.Services.GetRequiredService<ChatRunRegistry>().Get(DefaultUser.Id)!;
        await run.WaitForEventsAsync(1).WaitAsync(Timeout);

        var reading = Task.Run(async () =>
        {
            using var resp = await client.GetAsync("/api/chat/stream", HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            return await SseTestConsumer.ConsumeAsync(await resp.Content.ReadAsStreamAsync(), CancellationToken.None);
        });
        await Task.Delay(350); // Stille: mehrere Pings fällig
        gate.SetResult();

        var events = await reading.WaitAsync(Timeout);
        events.Select(e => e.Event).Where(e => e != "ping").Should().Equal("token", "token", "done");
        events.Should().Contain(e => e.Event == "ping");
    }

    [Fact]
    public async Task PostCancel_StopsRun_AndStreamEndsWithCancelled()
    {
        var gate = new TaskCompletionSource();
        _fakeLlm.QueueResponse(new TextDeltaChunk("Teil"), new GateChunk(gate.Task), new TextDeltaChunk("nie"));

        var app = Build();
        using var client = app.CreateClient();
        using var response = await PostChatHeadersAsync(client, "Hi");
        await app.Services.GetRequiredService<ChatRunRegistry>().Get(DefaultUser.Id)!.WaitForEventsAsync(1).WaitAsync(Timeout);

        using var cancel = await client.PostAsync("/api/chat/cancel", null);
        cancel.StatusCode.Should().Be(System.Net.HttpStatusCode.NoContent);

        var events = await SseTestConsumer.ConsumeAsync(await response.Content.ReadAsStreamAsync(), CancellationToken.None)
            .WaitAsync(Timeout);
        var last = events.Last();
        last.Event.Should().Be("error");
        JsonSerializer.Deserialize<JsonElement>(last.Data).GetProperty("code").GetString().Should().Be("cancelled");

        using var again = await client.PostAsync("/api/chat/cancel", null);
        again.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
    }

    public void Dispose() => _factory.Dispose();

    private sealed record HistoryDto(List<MessageDto> Messages);

    private sealed record MessageDto(
        long Id,
        string SessionId,
        string Role,
        string Content,
        string? ProposalsJson,
        bool Incomplete,
        DateTimeOffset CreatedAt);
}
