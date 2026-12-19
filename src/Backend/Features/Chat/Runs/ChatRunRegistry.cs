using Mediator;
using NauAssist.Backend.Features.Chat.SendMessage;
using NauAssist.Backend.Features.Infrastructure.Auth;

namespace NauAssist.Backend.Features.Chat.Runs;

/// <summary>Uhr der Lauf-Verwaltung (eigener Typ, damit Tests sie gezielt ersetzen können).</summary>
public sealed record ChatRunClock(Func<DateTimeOffset> Now);

/// <summary>
/// Hält je Nutzer höchstens einen aktiven Chat-Lauf. Der Lauf läuft in einem eigenen
/// DI-Scope und hängt am Lebenszyklus der App, nicht am HTTP-Request: Reißt die
/// Verbindung ab, arbeitet der Agent weiter und speichert die Antwort.
/// </summary>
public sealed class ChatRunRegistry
{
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
    public ChatRun? TryStart(string userId, string message)
    {
        ChatRun run;
        lock (_lock)
        {
            if (_runs.TryGetValue(userId, out var existing) && !existing.IsCompleted) return null;
            run = new ChatRun(
                userId,
                _clock.Now(),
                CancellationTokenSource.CreateLinkedTokenSource(_lifetime.ApplicationStopping));
            _runs[userId] = run;
        }

        _ = Task.Run(() => ExecuteAsync(run, message));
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

    /// <summary>Bricht den aktiven Lauf des Nutzers ab; <c>false</c>, wenn keiner läuft.</summary>
    public bool Cancel(string userId)
    {
        ChatRun? run;
        lock (_lock)
        {
            if (!_runs.TryGetValue(userId, out run) || run.IsCompleted) return false;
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

    private async Task ExecuteAsync(ChatRun run, string message)
    {
        var ct = run.Cts.Token;
        try
        {
            using var scope = _scopes.CreateScope();
            var sp = scope.ServiceProvider;
            sp.GetRequiredService<IUserContextSetter>().Set(run.UserId);
            var mediator = sp.GetRequiredService<IMediator>();

            await foreach (var ev in mediator.CreateStream(new SendMessageRequest(ChatSessions.Default, message), ct)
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
