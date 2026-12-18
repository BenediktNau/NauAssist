using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Endpoints;

public sealed class CalendarSettingsCalDavTests
{
    [Fact]
    public async Task GetCalendar_CalDav_ZeigtAnbieterUndVerbunden_OhnePasswort()
    {
        using var app = new TestAppFactory();
        var settings = new FakeSettingsRepo
        {
            CalendarProvider = CalendarProviderKind.CalDav,
            CalDav = new CalDavSettings("https://mail.example/cal/", "a@example.org", "geheim"),
        };
        var client = app.WithWebHostBuilder(b => b.ConfigureTestServices(svc =>
            svc.AddScoped<IAppSettingsRepository>(_ => settings))).CreateClient();

        var body = await client.GetStringAsync("/api/settings/calendar");
        var json = JsonDocument.Parse(body).RootElement;

        json.GetProperty("provider").GetString().Should().Be("caldav");
        json.GetProperty("isConnected").GetBoolean().Should().BeTrue();
        json.GetProperty("calDavUrl").GetString().Should().Be("https://mail.example/cal/");
        json.GetProperty("calDavUsername").GetString().Should().Be("a@example.org");
        body.Should().NotContain("geheim");
    }

    [Fact]
    public async Task GetCalendar_Default_Google()
    {
        using var app = new TestAppFactory();
        var client = app.CreateClient();

        var json = await client.GetFromJsonAsync<JsonElement>("/api/settings/calendar");

        json.GetProperty("provider").GetString().Should().Be("google");
        json.GetProperty("calDavUrl").ValueKind.Should().Be(JsonValueKind.Null);
    }
}
