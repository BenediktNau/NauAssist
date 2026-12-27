using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Agent;
using NauAssist.Backend.Features.Agent.Tools;
using NauAssist.Backend.Features.Calendar;
using NauAssist.Backend.Features.Calendar.CalendarContext;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Infrastructure.Time;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Agent;

public sealed class AgentRunnerTests
{
    private static readonly ClockContext DefaultClock = new ClockContext(
        () => DateTimeOffset.UtcNow, TimeZoneInfo.Utc);

    private static readonly CalendarContextBuilder DefaultCalendarContext = new CalendarContextBuilder(
        new FakeCalendarProvider(),
        new FakeSettingsRepo(searchHorizon: 14),
        TimeZoneInfo.Utc);

    private static readonly FakeSettingsRepo DefaultSettings = new FakeSettingsRepo();

    [Fact]
    public async Task Run_PureTextResponse_YieldsTokensAndDone()
    {
        var llm = new FakeLlmClient();
        llm.QueueResponse(
            new TextDeltaChunk("Hallo"),
            new TextDeltaChunk(", "),
            new TextDeltaChunk("Welt"));

        var runner = new AgentRunner(llm, Array.Empty<ITool>(),
            Options.Create(new AgentOptions()),
            NullLogger<AgentRunner>.Instance,
            DefaultClock,
            DefaultCalendarContext,
            DefaultSettings);

        var events = new List<AgentStreamEvent>();
        await foreach (var ev in runner.HandleAsync(
            new List<LlmMessage> { new("user", "Hi") }, CancellationToken.None))
        {
            events.Add(ev);
        }

        events.OfType<TokenEvent>().Select(t => t.Text).Should().Equal("Hallo", ", ", "Welt");
        events.Last().Should().BeOfType<DoneEvent>();
    }

    [Fact]
    public async Task Run_WhenLlmCallsTool_ExecutesAndFeedsResultBack()
    {
        var llm = new FakeLlmClient();
        llm.QueueResponse(new ToolCallChunk(new LlmToolCall(
            Id: "call-1",
            Name: "echo",
            Arguments: JsonDocument.Parse("""{"value":"hi"}""").RootElement)));
        llm.QueueResponse(new TextDeltaChunk("fertig"));

        var echoTool = new EchoTool();
        var runner = new AgentRunner(llm, new[] { (ITool)echoTool },
            Options.Create(new AgentOptions()),
            NullLogger<AgentRunner>.Instance,
            DefaultClock,
            DefaultCalendarContext,
            DefaultSettings);

        var events = new List<AgentStreamEvent>();
        await foreach (var ev in runner.HandleAsync(
            new List<LlmMessage> { new("user", "Hi") }, CancellationToken.None))
        {
            events.Add(ev);
        }

        events.OfType<ToolStartedEvent>().Should().Contain(ts => ts.Name == "echo");
        events.OfType<ToolFinishedEvent>().Should().Contain(tf => tf.Name == "echo" && tf.Ok);
        events.OfType<TokenEvent>().Single().Text.Should().Be("fertig");
        events.Last().Should().BeOfType<DoneEvent>();
        echoTool.ExecutionCount.Should().Be(1);
    }

    [Theory]
    [InlineData("echo", true)]
    [InlineData("create_mail_rule", false)]
    [InlineData("list_mail_folders", false)]
    public async Task Run_MarksUntrustedContent_ForAllButTrustedTools(string toolName, bool expectedUntrusted)
    {
        var llm = new FakeLlmClient();
        llm.QueueResponse(new ToolCallChunk(new LlmToolCall(
            Id: "call-1",
            Name: toolName,
            Arguments: JsonDocument.Parse("{}").RootElement)));
        llm.QueueResponse(new TextDeltaChunk("fertig"));
        var turn = new NauAssist.Backend.Features.Chat.ChatTurnContext();
        turn.Begin(DateTimeOffset.UtcNow);

        var runner = new AgentRunner(llm, new[] { (ITool)new NamedTool(toolName) },
            Options.Create(new AgentOptions()),
            NullLogger<AgentRunner>.Instance,
            DefaultClock,
            DefaultCalendarContext,
            DefaultSettings,
            turn);

        await foreach (var _ in runner.HandleAsync(new List<LlmMessage> { new("user", "Hi") }, CancellationToken.None))
        {
        }

        turn.UntrustedContentSeen.Should().Be(expectedUntrusted);
    }

    [Fact]
    public async Task Run_PresentProposalsTool_EmitsProposalsEvent_WithoutCallingTool()
    {
        var llm = new FakeLlmClient();
        llm.QueueResponse(new ToolCallChunk(new LlmToolCall(
            Id: "call-1",
            Name: "present_proposals",
            Arguments: JsonDocument.Parse("""
                {"slots":[
                    {"start":"2026-05-27T10:00:00+02:00","end":"2026-05-27T11:00:00+02:00","note":"Vormittag"},
                    {"start":"2026-05-27T14:00:00+02:00","end":"2026-05-27T15:00:00+02:00","note":"Nachmittag"}
                ]}
                """).RootElement)));
        llm.QueueResponse(new TextDeltaChunk("Zwei Slots für dich"));

        var present = new PresentProposalsTool();
        var runner = new AgentRunner(llm, new[] { (ITool)present },
            Options.Create(new AgentOptions()),
            NullLogger<AgentRunner>.Instance,
            DefaultClock,
            DefaultCalendarContext,
            DefaultSettings);

        var events = new List<AgentStreamEvent>();
        await foreach (var ev in runner.HandleAsync(
            new List<LlmMessage> { new("user", "Vorschläge?") }, CancellationToken.None))
        {
            events.Add(ev);
        }

        events.OfType<ProposalsEvent>().Should().HaveCount(1);
        events.OfType<ProposalsEvent>().Single().Slots.Should().HaveCount(2);
        events.OfType<TokenEvent>().Single().Text.Should().Be("Zwei Slots für dich");
    }

    [Fact]
    public async Task Run_PresentProposals_WithMalformedDate_SkipsInvalidSlot_NoCrash()
    {
        var llm = new FakeLlmClient();
        llm.QueueResponse(new ToolCallChunk(new LlmToolCall(
            Id: "call-1",
            Name: "present_proposals",
            Arguments: JsonDocument.Parse("""
                {"slots":[
                    {"start":"20to6-05-28T15:00:00+02:00","end":"2026-05-28T16:00:00+02:00"},
                    {"start":"2026-05-27T10:00:00+02:00","end":"2026-05-27T11:00:00+02:00","note":"valid"}
                ]}
                """).RootElement)));
        llm.QueueResponse(new TextDeltaChunk("done"));

        var runner = new AgentRunner(llm, new[] { (ITool)new PresentProposalsTool() },
            Options.Create(new AgentOptions()),
            NullLogger<AgentRunner>.Instance,
            DefaultClock,
            DefaultCalendarContext,
            DefaultSettings);

        var events = new List<AgentStreamEvent>();
        await foreach (var ev in runner.HandleAsync(
            new List<LlmMessage> { new("user", "?") }, CancellationToken.None))
        {
            events.Add(ev);
        }

        var proposals = events.OfType<ProposalsEvent>().Single();
        proposals.Slots.Should().HaveCount(1);
        proposals.Slots[0].Note.Should().Be("valid");
        events.Last().Should().BeOfType<DoneEvent>();
    }

    private static async Task<(List<AgentStreamEvent> Events, EchoTool Tool, FakeLlmClient Llm)> RunIntoLimitAsync(
        int serverDefault, int? ownLimit, int toolRounds, params LlmStreamChunk[] final)
    {
        var llm = new FakeLlmClient();
        for (var i = 0; i < toolRounds; i++)
        {
            llm.QueueResponse(new ToolCallChunk(new LlmToolCall(
                Id: $"call-{i}",
                Name: "echo",
                Arguments: JsonDocument.Parse("""{"value":"loop"}""").RootElement)));
        }
        llm.QueueResponse(final);

        var echoTool = new EchoTool();
        var runner = new AgentRunner(llm, new[] { (ITool)echoTool },
            Options.Create(new AgentOptions { MaxToolIterations = serverDefault }),
            NullLogger<AgentRunner>.Instance,
            DefaultClock,
            DefaultCalendarContext,
            new FakeSettingsRepo { MaxToolIterations = ownLimit });

        var events = new List<AgentStreamEvent>();
        await foreach (var ev in runner.HandleAsync(
            new List<LlmMessage> { new("user", "loop") }, CancellationToken.None))
        {
            events.Add(ev);
        }
        return (events, echoTool, llm);
    }

    [Fact]
    public async Task Run_AtIterationLimit_AnswersWithWhatItHas()
    {
        var (events, tool, llm) = await RunIntoLimitAsync(5, null, 5, new TextDeltaChunk("Bisher gefunden: nichts."));

        tool.ExecutionCount.Should().Be(5);
        events.OfType<TokenEvent>().Single().Text.Should().Be("Bisher gefunden: nichts.");
        events.Last().Should().BeOfType<DoneEvent>();
        llm.CapturedCalls.Last().Messages.Last().Content.Should().Contain("keine Tools mehr");
    }

    [Fact]
    public async Task Run_AtIterationLimit_IgnoresFurtherToolCalls_AndReportsIt()
    {
        var (events, tool, _) = await RunIntoLimitAsync(2, null, 2,
            new ToolCallChunk(new LlmToolCall("x", "echo", JsonDocument.Parse("""{"value":"noch mal"}""").RootElement)));

        tool.ExecutionCount.Should().Be(2);
        events.Last().Should().BeOfType<ErrorEvent>().Which.Message.Should().Contain("mach weiter");
    }

    [Theory]
    [InlineData(3, 3)]
    [InlineData(500, AgentOptions.MaxAllowedToolIterations)]
    public async Task Run_UsesOwnLimit_WithinBounds(int ownLimit, int expected)
    {
        var (_, tool, _) = await RunIntoLimitAsync(5, ownLimit, expected, new TextDeltaChunk("fertig"));

        tool.ExecutionCount.Should().Be(expected);
    }

    [Fact]
    public async Task Run_ToolThrows_EmitsToolFinishedNotOkAndContinues()
    {
        var llm = new FakeLlmClient();
        llm.QueueResponse(new ToolCallChunk(new LlmToolCall("c1", "boom", JsonDocument.Parse("{}").RootElement)));
        llm.QueueResponse(new TextDeltaChunk("hab den Fehler bemerkt"));

        var runner = new AgentRunner(llm, new[] { (ITool)new ThrowingTool() },
            Options.Create(new AgentOptions()),
            NullLogger<AgentRunner>.Instance,
            DefaultClock,
            DefaultCalendarContext,
            DefaultSettings);

        var events = new List<AgentStreamEvent>();
        await foreach (var ev in runner.HandleAsync(
            new List<LlmMessage> { new("user", "?") }, CancellationToken.None))
        {
            events.Add(ev);
        }

        events.OfType<ToolFinishedEvent>().Should().Contain(tf => tf.Name == "boom" && !tf.Ok);
        events.OfType<TokenEvent>().Single().Text.Should().Be("hab den Fehler bemerkt");
    }

    [Fact]
    public async Task Run_StoppedDuringTool_SkipsRemainingToolsAndThrows()
    {
        var llm = new FakeLlmClient();
        llm.QueueResponse(
            new ToolCallChunk(new LlmToolCall("c1", "stopper", JsonDocument.Parse("{}").RootElement)),
            new ToolCallChunk(new LlmToolCall("c2", "echo", JsonDocument.Parse("{}").RootElement)));

        using var cts = new CancellationTokenSource();
        var echo = new EchoTool();
        var runner = new AgentRunner(llm, new ITool[] { new StopperTool(cts), echo },
            Options.Create(new AgentOptions()),
            NullLogger<AgentRunner>.Instance,
            DefaultClock,
            DefaultCalendarContext,
            DefaultSettings);

        var act = async () =>
        {
            await foreach (var _ in runner.HandleAsync(new List<LlmMessage> { new("user", "Hi") }, cts.Token)) { }
        };

        await act.Should().ThrowAsync<OperationCanceledException>();
        echo.ExecutionCount.Should().Be(0);
    }

    /// <summary>Simuliert Stopp mitten im Werkzeug: bricht ab und wirft wie ein abgebrochener Aufruf.</summary>
    private sealed class StopperTool(CancellationTokenSource cts) : ITool
    {
        public string Name => "stopper";
        public string Description => "Stoppt.";
        public JsonElement ParameterSchema { get; } =
            JsonDocument.Parse("""{"type":"object"}""").RootElement;
        public Task<JsonElement> ExecuteAsync(JsonElement args, CancellationToken ct)
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(args);
        }
    }

    private sealed class EchoTool : ITool
    {
        public int ExecutionCount { get; private set; }
        public string Name => "echo";
        public string Description => "Echo-Test-Tool";
        public JsonElement ParameterSchema { get; } =
            JsonDocument.Parse("""{"type":"object"}""").RootElement;
        public Task<JsonElement> ExecuteAsync(JsonElement args, CancellationToken ct)
        {
            ExecutionCount++;
            return Task.FromResult(args);
        }
    }

    private sealed class NamedTool(string name) : ITool
    {
        public string Name => name;
        public string Description => "Test-Tool";
        public JsonElement ParameterSchema { get; } =
            JsonDocument.Parse("""{"type":"object"}""").RootElement;
        public Task<JsonElement> ExecuteAsync(JsonElement args, CancellationToken ct) =>
            Task.FromResult(JsonDocument.Parse("""{"ok":true}""").RootElement);
    }

    private sealed class ThrowingTool : ITool
    {
        public string Name => "boom";
        public string Description => "Wirft.";
        public JsonElement ParameterSchema { get; } =
            JsonDocument.Parse("""{"type":"object"}""").RootElement;
        public Task<JsonElement> ExecuteAsync(JsonElement args, CancellationToken ct) =>
            throw new InvalidOperationException("kaputt");
    }
}
