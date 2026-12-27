namespace NauAssist.Backend.Features.Chat;

/// <summary>Löscht abgelaufene Chat-Fotos: beim Start und danach stündlich, auch wenn niemand schreibt.</summary>
public sealed class ChatPhotoCleanup(IServiceScopeFactory scopes, ILogger<ChatPhotoCleanup> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            do
            {
                await RunOnceAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Herunterfahren.
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var now = scope.ServiceProvider.GetRequiredService<Func<DateTimeOffset>>()();
            await scope.ServiceProvider.GetRequiredService<MessageRepository>().DeleteExpiredImagesAsync(now, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Abgelaufene Chat-Fotos konnten nicht gelöscht werden.");
        }
    }
}
