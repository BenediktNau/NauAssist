namespace NauAssist.Backend.Features.WatchJobs.Notify;

/// <summary>Was beim Feuern eines Watch-Jobs verschickt wird — kanalneutral.</summary>
/// <param name="ValidFor">Danach ist die Meldung wertlos (Terminerinnerung): eilig zustellen, später gar nicht mehr.</param>
public sealed record WatchNotification(string Title, string Body, string? Url, string? Tag, TimeSpan? ValidFor = null);

/// <summary>
/// Ein Benachrichtigungskanal (webpush, pushover, …). Implementierungen werden über DI
/// als Collection eingesammelt; <see cref="Name"/> ist der Wire-Name, wie er in
/// <c>WatchJobNotify.Channels</c> steht.
/// </summary>
public interface INotificationChannel
{
    string Name { get; }

    /// <summary>Sendet; false, wenn der Kanal nicht konfiguriert ist oder nichts zugestellt wurde.</summary>
    Task<bool> SendAsync(WatchNotification notification, CancellationToken ct);
}
