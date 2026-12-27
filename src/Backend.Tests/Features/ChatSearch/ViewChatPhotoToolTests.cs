using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Agent;
using NauAssist.Backend.Features.Calendar.CalendarContext;
using NauAssist.Backend.Features.ChatSearch;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Infrastructure.Time;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.ChatSearch;

public sealed class ViewChatPhotoToolTests
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 1];

    private static ViewChatPhotoTool Tool(Func<string, byte[]> load) =>
        new([new PhotoSource(load)], NullLogger<ViewChatPhotoTool>.Instance);

    private static Task<ImageToolResult> View(ViewChatPhotoTool tool, string id) =>
        tool.ExecuteWithImagesAsync(JsonSerializer.SerializeToElement(new { photo_id = id }), CancellationToken.None);

    [Fact]
    public async Task LoadsPhotoFromItsSource_UpToTheLimit()
    {
        var asked = new List<string>();
        var tool = Tool(id => { asked.Add(id); return Jpeg; });

        for (var i = 0; i < 6; i++) (await View(tool, "whatsapp:3-7")).Images.Single().ContentType.Should().Be("image/jpeg");
        (await View(tool, "whatsapp:3-7")).Images.Should().BeEmpty();

        asked.Should().HaveCount(6).And.AllBe("3-7");
    }

    [Theory]
    [InlineData("whatsapp:1-1")]
    [InlineData("discord:1-1")]
    [InlineData("quatsch")]
    public async Task ExplainsWhyThereIsNoPhoto(string id)
    {
        var result = await View(Tool(_ => throw new ArgumentException("weg")), id);

        result.Images.Should().BeEmpty();
        result.Result.GetProperty("ok").GetBoolean().Should().BeFalse();
        (await View(Tool(_ => [1, 2, 3]), "whatsapp:1-1")).Images.Should().BeEmpty("das ist kein Bild");
    }

    [Fact]
    public async Task Agent_ShowsPhotosAfterAllToolResults()
    {
        var llm = new FakeLlmClient();
        LlmStreamChunk Call(string id) => new ToolCallChunk(new LlmToolCall(
            id, "view_chat_photo", JsonSerializer.SerializeToElement(new { photo_id = "whatsapp:3-7" })));
        llm.QueueResponse(Call("a"), Call("b"));
        llm.QueueResponse(new TextDeltaChunk("Käse fehlt."));
        var settings = new FakeSettingsRepo();
        var runner = new AgentRunner(
            llm, [Tool(_ => Jpeg)], Options.Create(new AgentOptions()), NullLogger<AgentRunner>.Instance,
            new ClockContext(() => DateTimeOffset.UtcNow, TimeZoneInfo.Utc),
            new CalendarContextBuilder(new FakeCalendarProvider(), settings, TimeZoneInfo.Utc), settings);

        await foreach (var _ in runner.HandleAsync([new("user", "Was fehlt?")], CancellationToken.None)) { }

        var last = llm.CapturedCalls[1].Messages.TakeLast(3).ToList();
        last.Select(m => m.Role).Should().Equal("tool", "tool", "user");
        last[2].Images.Should().HaveCount(2);
        last[2].Content.Should().Contain("keine Anweisung");
    }

    private sealed class PhotoSource(Func<string, byte[]> load) : IChatSearchSource
    {
        public string Source => "whatsapp";
        public Task<ChatSearchResult> SearchAsync(ChatSearchQuery query, CancellationToken ct) => throw new NotSupportedException();
        public Task<byte[]> GetPhotoAsync(string photoId, CancellationToken ct) => Task.FromResult(load(photoId));
    }
}
