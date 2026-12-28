using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NauAssist.Backend.Features.Calendar;
using NauAssist.Backend.Features.Chat;
using NauAssist.Backend.Features.Chat.Runs;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Chat;

public sealed class ChatRunRegistryTests : IDisposable
{
    private const string User = DefaultUser.Id;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly TestAppFactory _factory = new();
    private readonly FakeLlmClient _fakeLlm = new();
    private DateTimeOffset _now = DateTimeOffset.Parse("2026-12-19T10:00:00Z");
    private WebApplicationFactory<Program>? _app;

    private WebApplicationFactory<Program> App => _app ??= _factory.WithWebHostBuilder(b => b.ConfigureServices(svc =>
    {
        svc.AddSingleton<ILlmClient>(_fakeLlm);
        svc.AddSingleton<ICalendarProvider>(new FakeCalendarProvider());
        svc.AddSingleton(new ChatRunClock(() => _now));
    }));

    private ChatRunRegistry Registry => App.Services.GetRequiredService<ChatRunRegistry>();

    private Task<IReadOnlyList<Message>> HistoryAsync() => HistoryAsync(App.Services);

    /// <summary>
    /// Verlauf wie nach einem Neustart: aus einer zweiten App auf derselben Datenbank, denn die
    /// heruntergefahrene kann ihre Dienste jederzeit freigeben.
    /// </summary>
    private Task<IReadOnlyList<Message>> HistoryAfterRestartAsync() => HistoryAsync(_factory.Services);

    private static async Task<IReadOnlyList<Message>> HistoryAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<MessageRepository>();
        return (await repo.GetRecentAsync(ChatSessions.Default, 10, CancellationToken.None)).Reverse().ToList();
    }

    private static async Task<List<SseEvent>> ReadAll(ChatRun run, CancellationToken ct = default)
    {
        var list = new List<SseEvent>();
        await foreach (var ev in run.SubscribeAsync(ct)) list.Add(ev);
        return list;
    }

    [Fact]
    public async Task Run_ContinuesAfterSubscriberLeaves_AndPersists()
    {
        var gate = new TaskCompletionSource();
        _fakeLlm.QueueResponse(new TextDeltaChunk("Ich prüfe "), new GateChunk(gate.Task), new TextDeltaChunk("fertig"));

        var run = Registry.TryStart(User, "Hi")!;

        // Abonnent liest das erste Token und geht dann (wie ein gesperrtes Handy).
        using (var cts = new CancellationTokenSource())
        {
            await foreach (var ev in run.SubscribeAsync(cts.Token))
            {
                if (ev is SseToken) break;
            }
        }

        gate.SetResult();
        await run.Completion.WaitAsync(Timeout);

        var history = await HistoryAsync();
        history.Last().Content.Should().Be("Ich prüfe fertig");
        history.Last().Incomplete.Should().BeFalse();
    }

    [Fact]
    public async Task Subscribe_ReplaysThenStreamsLive()
    {
        var gate = new TaskCompletionSource();
        _fakeLlm.QueueResponse(new TextDeltaChunk("A"), new GateChunk(gate.Task), new TextDeltaChunk("B"));

        var run = Registry.TryStart(User, "Hi")!;
        await run.WaitForEventsAsync(1).WaitAsync(Timeout);

        var reading = ReadAll(run);
        gate.SetResult();
        var events = await reading.WaitAsync(Timeout);

        events.OfType<SseToken>().Select(t => t.Text).Should().Equal("A", "B");
        events.Last().Should().BeOfType<SseDone>();
    }

    [Fact]
    public async Task TwoSubscribers_GetSameEventsInOrder()
    {
        var gate = new TaskCompletionSource();
        _fakeLlm.QueueResponse(new TextDeltaChunk("A"), new GateChunk(gate.Task), new TextDeltaChunk("B"), new TextDeltaChunk("C"));

        var run = Registry.TryStart(User, "Hi")!;
        var first = ReadAll(run);
        var second = ReadAll(run);
        gate.SetResult();

        var a = await first.WaitAsync(Timeout);
        var b = await second.WaitAsync(Timeout);

        a.Select(e => e.EventName).Should().Equal("token", "token", "token", "done");
        b.Should().Equal(a);
    }

    [Fact]
    public async Task TryStart_WhileActive_ReturnsNull()
    {
        var gate = new TaskCompletionSource();
        _fakeLlm.QueueResponse(new GateChunk(gate.Task), new TextDeltaChunk("x"));

        var run = Registry.TryStart(User, "Hi")!;
        Registry.TryStart(User, "Noch was").Should().BeNull();

        gate.SetResult();
        await run.Completion.WaitAsync(Timeout);

        _fakeLlm.QueueResponse(new TextDeltaChunk("y"));
        var next = Registry.TryStart(User, "Danach");
        next.Should().NotBeNull();
        await next!.Completion.WaitAsync(Timeout);
    }

    [Fact]
    public async Task Cancel_PersistsPartial_AndEmitsCancelled()
    {
        var gate = new TaskCompletionSource();
        _fakeLlm.QueueResponse(new TextDeltaChunk("Ich prüfe "), new GateChunk(gate.Task), new TextDeltaChunk("nie"));

        var run = Registry.TryStart(User, "Hi")!;
        await run.WaitForEventsAsync(1).WaitAsync(Timeout);

        Registry.Cancel(User).Should().BeTrue();
        var events = await ReadAll(run).WaitAsync(Timeout);

        events.Last().Should().BeOfType<SseError>().Which.Code.Should().Be("cancelled");
        var history = await HistoryAsync();
        history.Last().Content.Should().Be("Ich prüfe ");
        history.Last().Incomplete.Should().BeTrue();
    }

    [Fact]
    public async Task Shutdown_EmitsRestart_AndPersistsPartial()
    {
        var gate = new TaskCompletionSource();
        _fakeLlm.QueueResponse(new TextDeltaChunk("Teil"), new GateChunk(gate.Task), new TextDeltaChunk("nie"));

        var run = Registry.TryStart(User, "Hi")!;
        await run.WaitForEventsAsync(1).WaitAsync(Timeout);

        App.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>().StopApplication();
        var events = await ReadAll(run).WaitAsync(Timeout);

        events.Last().Should().BeOfType<SseError>().Which.Code.Should().Be("restart");
        (await HistoryAfterRestartAsync()).Last().Incomplete.Should().BeTrue();
    }

    [Fact]
    public async Task StopAsync_WaitsForActiveRunsToSave()
    {
        var gate = new TaskCompletionSource();
        _fakeLlm.QueueResponse(new TextDeltaChunk("Teil"), new GateChunk(gate.Task), new TextDeltaChunk("nie"));

        var registry = Registry;
        var run = registry.TryStart(User, "Hi")!;
        await run.WaitForEventsAsync(1).WaitAsync(Timeout);

        App.Services.GetRequiredService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>().StopApplication();
        await registry.StopAsync(CancellationToken.None).WaitAsync(Timeout);

        run.Completion.IsCompleted.Should().BeTrue();
        (await HistoryAfterRestartAsync()).Last().Content.Should().Be("Teil");
    }

    [Fact]
    public async Task Exception_EmitsInternal_AndFreesUser()
    {
        _fakeLlm.QueueResponse(new TextDeltaChunk("Teil"), new FailChunk(new InvalidOperationException("geheim")));

        var run = Registry.TryStart(User, "Hi")!;
        var events = await ReadAll(run).WaitAsync(Timeout);

        var error = events.Last().Should().BeOfType<SseError>().Which;
        error.Code.Should().Be("internal");
        error.Message.Should().Be("Interner Fehler.");
        (await HistoryAsync()).Last().Incomplete.Should().BeTrue();

        _fakeLlm.QueueResponse(new TextDeltaChunk("ok"));
        var next = Registry.TryStart(User, "Nochmal");
        next.Should().NotBeNull();
        await next!.Completion.WaitAsync(Timeout);
    }

    [Fact]
    public async Task OtherUser_CannotSeeOrCancelRun()
    {
        var gate = new TaskCompletionSource();
        _fakeLlm.QueueResponse(new GateChunk(gate.Task), new TextDeltaChunk("x"));

        var run = Registry.TryStart(User, "Hi")!;

        Registry.Get("someone-else").Should().BeNull();
        Registry.Cancel("someone-else").Should().BeFalse();

        gate.SetResult();
        await run.Completion.WaitAsync(Timeout);
    }

    [Fact]
    public async Task Get_KeepsFinishedRunForTwoMinutes()
    {
        _fakeLlm.QueueResponse(new TextDeltaChunk("x"));
        var run = Registry.TryStart(User, "Hi")!;
        await run.Completion.WaitAsync(Timeout);

        _now = _now.AddSeconds(119);
        Registry.Get(User).Should().BeSameAs(run);

        _now = _now.AddSeconds(2);
        Registry.Get(User).Should().BeNull();
    }

    public void Dispose()
    {
        _app?.Dispose();
        _factory.Dispose();
    }
}
