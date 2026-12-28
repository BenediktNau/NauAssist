using NauAssist.Backend.Features.Infrastructure.Auth;

namespace NauAssist.Backend.Features.Notifications;

/// <summary>
/// Schaut jede Minute je Nutzer nach anstehenden Terminen und neuen Mails. Unabhängig vom Takt des
/// Agenten und ohne Sprachmodell — sonst käme eine Erinnerung bis zu 20 Minuten zu spät.
/// </summary>
public sealed class NotificationScheduler : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private const int MaxParallelUsers = 4;

    private readonly IServiceProvider _services;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ILogger<NotificationScheduler> _logger;

    public NotificationScheduler(
        IServiceProvider services, Func<DateTimeOffset> clock, ILogger<NotificationScheduler> logger)
    {
        _services = services;
        _clock = clock;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await RunTickAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    _logger.LogError(ex, "Benachrichtigungs-Durchlauf fehlgeschlagen.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Herunterfahren
        }
    }

    /// <summary>Ein Durchlauf über alle Nutzer. Public für Tests.</summary>
    public async Task RunTickAsync(CancellationToken ct)
    {
        IReadOnlyList<UserRecord> users;
        using (var scope = _services.CreateScope())
        {
            users = await scope.ServiceProvider.GetRequiredService<UserRepository>().ListAsync(ct);
        }

        await Parallel.ForEachAsync(
            users,
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallelUsers, CancellationToken = ct },
            async (user, token) => await RunUserAsync(user.Id, token));
    }

    private async Task RunUserAsync(string userId, CancellationToken ct)
    {
        try
        {
            using var scope = _services.CreateScope();
            var sp = scope.ServiceProvider;
            sp.GetRequiredService<IUserContextSetter>().Set(userId);

            var preferences = await sp.GetRequiredService<NotificationPreferencesRepository>().GetAsync(ct);
            if (!await sp.GetRequiredService<UserNotifier>().CanReachAsync(preferences, ct)) return;

            // Termine zuerst: Ein träger Mailserver darf die Erinnerung nicht aufhalten.
            await sp.GetRequiredService<EventReminder>().RunAsync(preferences, _clock(), ct);
            await sp.GetRequiredService<NewMailNotifier>().RunAsync(preferences, _clock(), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Benachrichtigungen für User {UserId} fehlgeschlagen.", userId);
        }
    }
}
