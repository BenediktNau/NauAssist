using System.Text.Json;
using Microsoft.Extensions.Logging;
using NauAssist.Backend.Features.Settings;
using WebPush;

namespace NauAssist.Backend.Features.AutonomousAgent.Push;

/// <summary>
/// Sendet Push-Notifications an alle aktiven Subscriptions.
/// Räumt 410-Gone-/404-Subscriptions automatisch aus der DB.
/// </summary>
public sealed class WebPushSender
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>SSRF-gehärteter Client: Push-Endpoints stammen vom Browser/User und sind untrusted.</summary>
    public const string HttpClientName = "WebPush";

    private readonly PushSubscriptionRepository _subs;
    private readonly IHttpClientFactory _httpFactory;
    private readonly IAppSettingsRepository _settings;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ILogger<WebPushSender> _logger;

    public WebPushSender(
        PushSubscriptionRepository subs,
        IHttpClientFactory httpFactory,
        IAppSettingsRepository settings,
        Func<DateTimeOffset> clock,
        ILogger<WebPushSender> logger)
    {
        _subs = subs;
        _httpFactory = httpFactory;
        _settings = settings;
        _clock = clock;
        _logger = logger;
    }

    public async Task<PushResult> BroadcastAsync(PushNotificationPayload payload, CancellationToken ct, TimeSpan? validFor = null)
    {
        var vapid = await _settings.GetVapidAsync(ct);
        if (!vapid.IsConfigured)
        {
            _logger.LogWarning("VAPID nicht konfiguriert — Push wird übersprungen.");
            return new PushResult(0, 0, null);
        }

        var subs = await _subs.ListAsync(ct);
        if (subs.Count == 0) return new PushResult(0, 0, null);

        var details = new VapidDetails(vapid.Subject, vapid.PublicKey, vapid.PrivateKey);
        var client = new WebPushClient(_httpFactory.CreateClient(HttpClientName));
        var json = JsonSerializer.Serialize(payload, JsonOpts);
        var options = new Dictionary<string, object>
        {
            ["vapidDetails"] = details,
            // Ohne das hält Android Meldungen im Ruhezustand zurück, bis das Handy wieder benutzt wird.
            ["headers"] = new Dictionary<string, object> { ["Urgency"] = "high" },
        };
        var expiresAt = _clock() + validFor;
        var sent = 0;
        string? error = null;

        foreach (var sub in subs)
        {
            if (expiresAt is { } end)
            {
                var left = (int)(end - _clock()).TotalSeconds;
                if (left <= 0) break;
                options["TTL"] = left;
            }
            var target = new WebPush.PushSubscription(sub.Endpoint, sub.P256dh, sub.Auth);
            try
            {
                await client.SendNotificationAsync(target, json, options, ct);
                await _subs.TouchAsync(sub.Id, _clock(), ct);
                sent++;
            }
            catch (WebPushException ex) when (
                ex.StatusCode == System.Net.HttpStatusCode.Gone
                || ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                _logger.LogInformation(
                    "Push-Endpoint {Endpoint} ist abgelaufen ({Status}) — Subscription wird entfernt.",
                    sub.Endpoint, (int)ex.StatusCode);
                await _subs.DeleteAsync(sub.Id, ct);
                error = "Die Anmeldung des Geräts ist abgelaufen. Bitte Push dort aus- und wieder einschalten.";
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Push an Subscription {Id} fehlgeschlagen.", sub.Id);
                error = ex is WebPushException rejected
                    ? $"{target.Endpoint.Split('/')[2]} hat abgelehnt (Status {(int)rejected.StatusCode})."
                    : "Der Push-Dienst war nicht erreichbar.";
            }
        }

        return new PushResult(subs.Count, sent, error);
    }
}

/// <param name="Devices">Angemeldete Geräte des Nutzers.</param>
/// <param name="Sent">Davon vom Push-Dienst angenommen.</param>
/// <param name="Error">Letzter Fehler, falls nicht alle angenommen wurden.</param>
public sealed record PushResult(int Devices, int Sent, string? Error);

public sealed record PushNotificationPayload(
    string Title,
    string Body,
    string? Url,
    string? Tag);
