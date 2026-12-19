using System.Net;
using AwesomeAssertions;
using NauAssist.Backend.Features.Calendar.CalDav;
using NauAssist.Backend.Features.Calendar.Google;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Calendar.CalDav;

public sealed class CalDavClientTests
{
    private const string Ics = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:x\r\nDTSTART:20261220T100000Z\r\nDTEND:20261220T110000Z\r\nSUMMARY:Test\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

    private static (CalDavClient Client, FakeCalDavServer Server) Create()
    {
        var server = new FakeCalDavServer();
        var http = new HttpClient(server);
        var settings = new CalDavSettings(FakeCalDavServer.Base + FakeCalDavServer.Collection, "a@example.org", "pw");
        return (new CalDavClient(http, settings), server);
    }

    [Fact]
    public async Task Query_SendetReportMitTimeRange_UndParstHrefEtagDaten()
    {
        var (client, server) = Create();
        var href = server.Put("x.ics", Ics);

        var res = await client.QueryAsync(
            DateTimeOffset.Parse("2026-12-20T00:00:00Z"), DateTimeOffset.Parse("2026-12-21T00:00:00Z"), CancellationToken.None);

        var req = server.Requests.Single();
        req.Method.Method.Should().Be("REPORT");
        req.Headers["Depth"].Should().Be("1");
        req.Headers["Authorization"].Should().StartWith("Basic ");
        req.Body.Should().Contain("start=\"20261220T000000Z\"").And.Contain("end=\"20261221T000000Z\"");
        res.Should().ContainSingle();
        res[0].Href.Should().Be(href);
        res[0].ETag.Should().Be("\"e1\"");
        res[0].CalendarData.Should().Contain("SUMMARY:Test");
    }

    [Fact]
    public async Task Query_401_WirftNotAuthenticated()
    {
        var (client, server) = Create();
        server.ForceStatus = HttpStatusCode.Unauthorized;

        var act = () => client.QueryAsync(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1), CancellationToken.None);

        await act.Should().ThrowAsync<NotAuthenticatedException>();
    }

    [Fact]
    public async Task Create_PutMitIfNoneMatch_LiefertHref()
    {
        var (client, server) = Create();

        var href = await client.CreateAsync(Ics, CancellationToken.None);

        href.Should().StartWith(FakeCalDavServer.Collection).And.EndWith(".ics");
        server.Requests.Single().Headers["If-None-Match"].Should().Be("*");
        server.Ics(href).Should().Be(Ics);
    }

    [Fact]
    public async Task Put_SendetIfMatch()
    {
        var (client, server) = Create();
        var href = server.Put("x.ics", Ics);
        var current = await client.GetAsync(href, CancellationToken.None);

        await client.PutAsync(href, Ics.Replace("Test", "Neu"), current!.ETag, CancellationToken.None);

        server.Requests.Last().Headers["If-Match"].Should().Be("\"e1\"");
        server.Ics(href).Should().Contain("SUMMARY:Neu");
    }

    [Fact]
    public async Task Discover_FindetPersonal()
    {
        var server = new FakeCalDavServer();
        server.Calendars.Clear();
        server.Calendars.Add(("/SOGo/dav/a@example.org/Calendar/tasks/", false));
        server.Calendars.Add((FakeCalDavServer.Collection, true));

        var url = await CalDavClient.DiscoverCalendarAsync(new HttpClient(server),
            new Uri(FakeCalDavServer.Base + "/SOGo/dav/a@example.org/Calendar/"), "a@example.org", "pw", CancellationToken.None);

        url.Should().Be(FakeCalDavServer.Base + FakeCalDavServer.Collection);
        server.Requests.Single().Method.Method.Should().Be("PROPFIND");
    }

    [Fact]
    public async Task Discover_KeinKalender_Null()
    {
        var server = new FakeCalDavServer();
        server.Calendars.Clear();

        var url = await CalDavClient.DiscoverCalendarAsync(new HttpClient(server),
            new Uri(FakeCalDavServer.Base + "/SOGo/dav/a@example.org/Calendar/"), "a@example.org", "pw", CancellationToken.None);

        url.Should().BeNull();
    }
}
