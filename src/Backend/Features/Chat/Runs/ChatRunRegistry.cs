using Mediator;
using NauAssist.Backend.Features.Chat.SendMessage;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;

namespace NauAssist.Backend.Features.Chat.Runs;

/// <summary>Uhr der Lauf-Verwaltung (eigener Typ, damit Tests sie gezielt ersetzen können).</summary>
public sealed record ChatRunClock(Func<DateTimeOffset> Now);

/// <summary>
/// Hält je Nutzer höchstens einen aktiven Chat-Lauf. Der Lauf läuft in einem eigenen
/// DI-Scope und hängt am Lebenszyklus der App, nicht am HTTP-Request: Reißt die
/// Verbindung ab, arbeitet der Agent weiter und speichert die Antwort.
/// </summary>
public sealed class ChatRunRegistry : IHostedService
{
    /// <summary>So lange wartet das Herunterfahren darauf, dass abgebrochene Läufe ihren Teiltext speichern.</summary>
    public static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(10);

    /// <summary>So lange bleibt ein beendeter Lauf zum Wiederverbinden abrufbar.</summary>
    public static readonly TimeSpan RetainFinished = TimeSpan.FromMinutes(2);

    private readonly object _lock = new();
    private readonly Dictionary<string, ChatRun> _runs = new(StringComparer.Ordinal);
    private readonly IServiceScopeFactory _scopes;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ChatRunClock _clock;
    private readonly ILogger<ChatRunRegistry> _logger;

    public ChatRunRegistry(
        IServiceScopeFactory scopes,
        IHostApplicationLifetime lifetime,
        ChatRunClock clock,
        ILogger<ChatRunRegistry> logger)
    {
        _scopes = scopes;
        _lifetime = lifetime;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Startet einen Lauf; <c>null</c>, wenn für den Nutzer schon einer läuft.</summary>
    public ChatRun? TryStart(string userId, string message, string? runId = null, ChatViewContext? view = null, long? draftAccountId = null,
        IReadOnlyList<LlmImage>? images = null)
    {
        ChatRun run;
        lock (_lock)
        {
            if (_runs.TryGetValue(userId, out var existing) && !existing.IsCompleted) return null;
            RemoveExpiredLocked();
            run = new ChatRun(
                string.IsNullOrWhiteSpace(runId) ? Guid.NewGuid().ToString("N") : runId,
                userId,
                _clock.Now(),
                CancellationTokenSource.CreateLinkedTokenSource(_lifetime.ApplicationStopping));
            _runs[userId] = run;
        }

        _ = Task.Run(() => ExecuteAsync(run, message, view, draftAccountId, images));
        return run;
    }

    /// <summary>Aktiver oder vor höchstens <see cref="RetainFinished"/> beendeter Lauf des Nutzers.</summary>
    public ChatRun? Get(string userId)
    {
        lock (_lock)
        {
            if (!_runs.TryGetValue(userId, out var run)) return null;
            if (run.CompletedAt is { } done && _clock.Now() - done > RetainFinished)
            {
                _runs.Remove(userId);
                return null;
            }
            return run;
        }
    }

    /// <summary>Bricht den aktiven Lauf des Nutzers ab (bei <paramref name="runId"/> nur genau diesen); <c>false</c>, wenn keiner läuft.</summary>
    public bool Cancel(string userId, string? runId = null)
    {
        ChatRun? run;
        lock (_lock)
        {
            if (!_runs.TryGetValue(userId, out run) || run.IsCompleted) return false;
            if (runId is not null && run.Id != runId) return false;
        }
        try
        {
            run.Cts.Cancel();
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false; // Lauf ist genau jetzt zu Ende gegangen.
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Beim Herunterfahren (nach ApplicationStopping, das die Läufe abbricht): warten, bis
    /// die Läufe ihren Teiltext gespeichert haben — sonst endet der Prozess mittendrin.
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Task[] active;
        lock (_lock)
        {
            active = _runs.Values.Where(r => !r.IsCompleted).Select(r => r.Completion).ToArray();
        }
        if (active.Length == 0) return;
        try
        {
            await Task.WhenAll(active).WaitAsync(ShutdownGrace, cancellationToken);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            _logger.LogWarning("Herunterfahren: {Count} Chat-Läufe nicht rechtzeitig beendet.", active.Length);
        }
    }

    /// <summary>Beendete Läufe aller Nutzer nach der Haltezeit verwerfen (Puffer freigeben).</summary>
    private void RemoveExpiredLocked()
    {
        var now = _clock.Now();
        foreach (var (key, run) in _runs.ToArray())
        {
            if (run.CompletedAt is { } done && now - done > RetainFinished) _runs.Remove(key);
        }
    }

    private async Task ExecuteAsync(ChatRun run, string message, ChatViewContext? view, long? draftAccountId, IReadOnlyList<LlmImage>? images)
    {
        var ct = run.Cts.Token;
        try
        {
            using var scope = _scopes.CreateScope();
            var sp = scope.ServiceProvider;
            sp.GetRequiredService<IUserContextSetter>().Set(run.UserId);
            var mediator = sp.GetRequiredService<IMediator>();

            await foreach (var ev in mediator.CreateStream(new SendMessageRequest(ChatSessions.Default, message, view, draftAccountId, images), ct)
                               .WithCancellation(ct))
            {
                run.Publish(ev);
            }
        }
        catch (OperationCanceledException) when (_lifetime.ApplicationStopping.IsCancellationRequested)
        {
            // Neustart (z. B. Deploy): Teiltext ist gespeichert, die Nachricht muss neu gesendet werden.
            run.Publish(new SseError("Der Server wurde neu gestartet – bitte erneut senden.", Code: "restart"));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            run.Publish(new SseError("Abgebrochen.", Code: "cancelled"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Chat-Lauf für User {UserId} fehlgeschlagen.", run.UserId);
            run.Publish(new SseError("Interner Fehler.", Code: "internal"));
        }
        finally
        {
            run.Complete(_clock.Now());
            run.Cts.Dispose();
        }
    }
}
