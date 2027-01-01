using System.Net;
using System.Security.Cryptography;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using NauAssist.Backend.Features.AutonomousAgent.Push;
using NauAssist.Backend.Features.WatchJobs.Notify;
using NauAssist.Backend.Tests.Helpers;
using WebPush;

namespace NauAssist.Backend.Tests.Features.Notifications;

public sealed class WebPushSenderTests
{
    /// <summary>Mails haben kein Ablaufdatum, Termine schon. Beide müssen ein schlafendes Handy erreichen.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(15)]
    public async Task Push_WakesEverySleepingDevice(int? validMinutes)
    {
        using var factory = new TestAppFactory();
        var service = new PushService();
        using var app = factory.WithWebHostBuilder(b => b.ConfigureServices(svc =>
            svc.AddHttpClient(WebPushSender.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => service)));
        using var scope = app.Services.CreateScope();
        var ct = CancellationToken.None;
        await scope.ServiceProvider.GetRequiredService<VapidBootstrapper>().EnsureKeysAsync(ct);
        var subscriptions = scope.ServiceProvider.GetRequiredService<PushSubscriptionRepository>();
        foreach (var device in (string[])["handy", "tablet"])
        {
            await subscriptions.UpsertAsync(
                $"https://push.example/{device}", VapidHelper.GenerateVapidKeys().PublicKey,
                Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)), null, DateTimeOffset.UtcNow, ct);
        }

        var channel = scope.ServiceProvider.GetServices<INotificationChannel>().Single(c => c.Name == "webpush");
        var sent = await channel.SendAsync(
            new WatchNotification("Anna", "Hallo", "/?mail", "mail-1",
                validMinutes is { } m ? TimeSpan.FromMinutes(m) : null), ct);

        sent.Should().BeTrue();
        service.Urgencies.Should().Equal("high", "high");
    }

    private sealed class PushService : HttpMessageHandler
    {
        public List<string> Urgencies { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Urgencies.Add(request.Headers.TryGetValues("Urgency", out var v) ? string.Join(",", v) : "(fehlt)");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created));
        }
    }
}
