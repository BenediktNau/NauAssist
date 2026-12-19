using System.Runtime.CompilerServices;

namespace NauAssist.Backend.Features.Chat.Runs;

/// <summary>
/// Ein laufender oder gerade beendeter Chat-Lauf. Sammelt alle SSE-Ereignisse,
/// damit Abonnenten (auch nach einem Verbindungsabbruch) erst alles Bisherige
/// und danach live die neuen Ereignisse bekommen.
/// </summary>
public sealed class ChatRun
{
    private readonly object _lock = new();
    private readonly List<SseEvent> _events = new();
    private TaskCompletionSource _changed = NewSignal();
    private readonly TaskCompletionSource _completion = NewSignal();
    private bool _completed;

    internal ChatRun(string userId, DateTimeOffset startedAt, CancellationTokenSource cts)
    {
        UserId = userId;
        StartedAt = startedAt;
        Cts = cts;
    }

    public string UserId { get; }
    public DateTimeOffset StartedAt { get; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public bool IsCompleted { get { lock (_lock) return _completed; } }

    /// <summary>Abgeschlossen, sobald der Lauf vorbei ist (Ende, Fehler oder Abbruch).</summary>
    public Task Completion => _completion.Task;

    internal CancellationTokenSource Cts { get; }

    internal void Publish(SseEvent ev)
    {
        lock (_lock)
        {
            _events.Add(ev);
            SignalLocked();
        }
    }

    internal void Complete(DateTimeOffset at)
    {
        lock (_lock)
        {
            CompletedAt = at;
            _completed = true;
            SignalLocked();
        }
        _completion.TrySetResult();
    }

    /// <summary>Liefert alle bisherigen Ereignisse und danach live die neuen; endet mit dem Lauf.</summary>
    public async IAsyncEnumerable<SseEvent> SubscribeAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var index = 0;
        while (true)
        {
            SseEvent[] batch;
            bool done;
            Task wait;
            lock (_lock)
            {
                batch = _events.Skip(index).ToArray();
                index += batch.Length;
                done = _completed;
                wait = _changed.Task;
            }

            foreach (var ev in batch) yield return ev;
            if (done) yield break;
            await wait.WaitAsync(ct);
        }
    }

    /// <summary>Wartet, bis mindestens <paramref name="count"/> Ereignisse da sind oder der Lauf endet.</summary>
    public async Task WaitForEventsAsync(int count, CancellationToken ct = default)
    {
        while (true)
        {
            Task wait;
            lock (_lock)
            {
                if (_events.Count >= count || _completed) return;
                wait = _changed.Task;
            }
            await wait.WaitAsync(ct);
        }
    }

    private void SignalLocked()
    {
        var old = _changed;
        _changed = NewSignal();
        old.TrySetResult();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
