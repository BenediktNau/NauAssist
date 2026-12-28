using System.Text.Json;
using NauAssist.Backend.Features.AutonomousAgent.Push;
using NauAssist.Backend.Features.Events;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Features.WatchJobs.Notify;

namespace NauAssist.Backend.Features.Notifications;

/// <summary>Bringt eine Meldung zum Nutzer: live in die offene App, per Push und auf Wunsch über Pushover.</summary>
public sealed class UserNotifier
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly ProactiveEventBroker _broker;
    private readonly IReadOnlyList<INotificationChannel> _channels;
    private readonly PushSubscriptionRepository _subscriptions;
    private readonly IAppSettingsRepository _settings;
    private readonly IUserContext _user;
    private readonly ILogger<UserNotifier> _logger;

    public UserNotifier(
        ProactiveEventBroker broker,
        IEnumerable<INotificationChannel> channels,
        PushSubscriptionRepository subscriptions,
        IAppSettingsRepository settings,
        IUserContext user,
        ILogger<UserNotifier> logger)
    {
        _broker = broker;
        _channels = channels.ToList();
        _subscriptions = subscriptions;
        _settings = settings;
        _user = user;
        _logger = logger;
    }

    /// <summary>Ist gerade überhaupt jemand zu erreichen? Sonst lohnt kein Blick ins Postfach.</summary>
    public async Task<bool> CanReachAsync(NotificationPreferences preferences, CancellationToken ct) =>
        _broker.HasSubscribers(_user.UserId)
        || (await _subscriptions.ListAsync(ct)).Count > 0
        || (preferences.Pushover && (await _settings.GetPushoverAsync(ct)).IsConfigured);

    /// <param name="kind"><c>mail_new</c> oder <c>event_reminder</c> — Name des Ereignisses in der offenen App.</param>
    public async Task SendAsync(string kind, WatchNotification notification, NotificationPreferences preferences, CancellationToken ct)
    {
        _broker.Publish(_user.UserId, new ProactiveEvent(kind, JsonSerializer.Serialize(
            new { notification.Title, notification.Body, notification.Url, notification.Tag }, JsonOpts)));

        foreach (var channel in _channels.Where(c => c.Name == "webpush" || (preferences.Pushover && c.Name == "pushover")))
        {
            try
            {
                await channel.SendAsync(notification, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Benachrichtigung über '{Channel}' fehlgeschlagen.", channel.Name);
            }
        }
    }
}
