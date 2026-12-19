using System.Threading.Channels;

namespace NauAssist.Backend.Features.Calendar.Categories;

/// <summary>Ein Zeitraum, dessen Termine zeitnah eingeordnet werden sollen (z. B. ein gerade angelegter Termin).</summary>
public sealed record CategorizationJob(string UserId, DateTimeOffset From, DateTimeOffset To);

/// <summary>
/// In-Memory-Warteschlange für frisch angelegte Termine. Verlorene Einträge (Neustart) holt der
/// periodische Durchgang des <see cref="CategorizationScheduler"/> nach.
/// </summary>
public sealed class CategorizationQueue
{
    private readonly Channel<CategorizationJob> _channel = Channel.CreateBounded<CategorizationJob>(
        new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.DropOldest });

    public void Enqueue(CategorizationJob job) => _channel.Writer.TryWrite(job);

    public ChannelReader<CategorizationJob> Reader => _channel.Reader;
}
