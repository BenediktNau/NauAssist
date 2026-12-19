using System.Net;
using System.Net.Http.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NauAssist.Backend.Features.Calendar.CalDav;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Endpoints;

/// <summary>CalDAV-IDs über die REST-Routen: so, wie das Frontend sie kodiert (encodeURIComponent).</summary>
public sealed class CalendarEndpointsCalDavTests : IDisposable
{
    private const string Ics =
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:e1\r\nDTSTART:20261217T120000Z\r\nDTEND:20261217T130000Z\r\nSUMMARY:Essen\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

    private readonly TestAppFactory _app = new();
    private readonly FakeCalDavServer _dav = new();
    private readonly WebApplicationFactory<Program> _derived;

    public CalendarEndpointsCalDavTests()
    {
        var settings = new FakeSettingsRepo
        {
            CalendarProvider = CalendarProviderKind.CalDav,
            CalDav = new CalDavSettings(FakeCalDavServer.Base + FakeCalDavServer.Collection, "a@example.org", "pw"),
        };
        _derived = _app.WithWebHostBuilder(b => b.ConfigureTestServices(svc =>
        {
            svc.AddScoped<IAppSettingsRepository>(_ => settings);
            svc.AddHttpClient(LlmHttp.TrustedClientName).ConfigurePrimaryHttpMessageHandler(() => _dav);
            svc.AddHttpClient(LlmHttp.GuardedClientName).ConfigurePrimaryHttpMessageHandler(() => _dav);
        }));
    }

    public void Dispose()
    {
        _derived.Dispose();
        _app.Dispose();
    }

    private static string Route(string id) => "/api/calendar/events/" + Uri.EscapeDataString(id);

    [Fact]
    public async Task Delete_MitCalDavId_LoeschtWirklich()
    {
        var href = _dav.Put("e1.ics", Ics);

        var res = await _derived.CreateClient().DeleteAsync(Route(CalDavCalendarProvider.EncodeId(href, null)) + "?scope=instance");

        res.StatusCode.Should().Be(HttpStatusCode.NoContent);
        _dav.Exists(href).Should().BeFalse();
    }

    [Fact]
    public async Task Patch_MitCalDavId_Aendert()
    {
        var href = _dav.Put("e1.ics", Ics);

        var res = await _derived.CreateClient().PatchAsJsonAsync(
            Route(CalDavCalendarProvider.EncodeId(href, null)) + "?scope=instance", new { title = "Mittag" });

        res.StatusCode.Should().Be(HttpStatusCode.NoContent);
        _dav.Ics(href).Should().Contain("SUMMARY:Mittag");
    }

    [Fact]
    public async Task Patch_UnbekannterTermin_404()
    {
        var res = await _derived.CreateClient().PatchAsJsonAsync(
            Route(CalDavCalendarProvider.EncodeId(FakeCalDavServer.Collection + "weg.ics", null)) + "?scope=instance",
            new { title = "x" });

        res.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Patch_EtagKonflikt_409()
    {
        var href = _dav.Put("e1.ics", Ics);
        _dav.ForcePutStatus = HttpStatusCode.PreconditionFailed;

        var res = await _derived.CreateClient().PatchAsJsonAsync(
            Route(CalDavCalendarProvider.EncodeId(href, null)) + "?scope=instance", new { title = "x" });

        res.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }
}
