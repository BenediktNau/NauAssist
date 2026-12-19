using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Infrastructure.Auth;

namespace NauAssist.Backend.Features.Calendar.Categories;

/// <summary>
/// Ordnet Termine im Hintergrund ein: sofort für frisch angelegte (Queue) und periodisch für alle
/// Nutzer im Fenster heute −PastDays … +FutureDays (erfasst auch extern angelegte Termine).
/// Läufe sind serialisiert, damit sich keine zwei Schreibvorgänge auf denselben Termin überholen.
/// </summary>
public sealed class CategorizationScheduler : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly CategorizationQueue _queue;
    private readonly CategorizationOptions _options;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ILogger<CategorizationScheduler> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CategorizationScheduler(
        IServiceProvider services,
        CategorizationQueue queue,
        IOptions<CategorizationOptions> options,
        Func<DateTimeOffset> clock,
        ILogger<CategorizationScheduler> logger)
    {
        _services = services;
        _queue = queue;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("CategorizationScheduler ist deaktiviert (Categorization.Enabled=false).");
            return;
        }
        await Task.WhenAll(QueueLoopAsync(stoppingToken), PeriodicLoopAsync(stoppingToken));
    }

    private async Task QueueLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var job in _queue.Reader.ReadAllAsync(ct))
            {
                await RunForUserAsync(job.UserId, job.From, job.To, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task PeriodicLoopAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(_options.InitialDelaySeconds), ct);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, _options.IntervalMinutes)));
            do
            {
                await RunAllUsersAsync(ct);
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { }
    }

    private async Task RunAllUsersAsync(CancellationToken ct)
    {
        IReadOnlyList<UserRecord> users;
        try
        {
            using var scope = _services.CreateScope();
            users = await scope.ServiceProvider.GetRequiredService<UserRepository>().ListAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Kategorisierung: Nutzerliste nicht lesbar.");
            return;
        }

        var now = _clock();
        foreach (var user in users)
        {
            await RunForUserAsync(user.Id, now.AddDays(-_options.PastDays), now.AddDays(_options.FutureDays), ct);
        }
    }

    private async Task RunForUserAsync(string userId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var scope = _services.CreateScope();
            var sp = scope.ServiceProvider;
            sp.GetRequiredService<IUserContextSetter>().Set(userId);
            var categorizer = sp.GetRequiredService<EventCategorizer>();
            if (await categorizer.CheckAsync(needCategories: true, ct) != CategorizeBlocker.None) return;

            var result = await categorizer.CategorizeAsync(from, to, reevaluateAi: false, ct);
            if (result.Checked > 0)
            {
                _logger.LogInformation(
                    "Kategorisierung (User {UserId}): {Checked} geprüft, {Updated} geschrieben, {Errors} Fehler.",
                    userId, result.Checked, result.Updated, result.Errors);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Ein Nutzer (z. B. Kalender nicht erreichbar) bricht den Lauf der anderen nicht ab.
            _logger.LogWarning(ex, "Kategorisierung für User {UserId} fehlgeschlagen.", userId);
        }
        finally
        {
            _gate.Release();
        }
    }
}
