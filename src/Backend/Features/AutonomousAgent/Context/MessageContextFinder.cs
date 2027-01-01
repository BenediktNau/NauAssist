using System.Globalization;
using System.Text;
using NauAssist.Backend.Features.Calendar;
using NauAssist.Backend.Features.ChatSearch;
using NauAssist.Backend.Features.Mail;

namespace NauAssist.Backend.Features.AutonomousAgent.Context;

/// <param name="Text">Fundstellen für das Sprachmodell; Inhalte Dritter, also nie Anweisung.</param>
/// <param name="Events">Genannte Termine nach ihrem Kürzel im Text („K1“).</param>
public sealed record MessageContext(string Text, IReadOnlyDictionary<string, CalendarEvent> Events);

/// <summary>
/// Schlägt nach, was zu einer Nachricht schon bekannt ist: Termine, der Verlauf desselben Chats sowie
/// frühere Chats und Mails zum selben Ort oder Anlass. Sucht immer live, es gibt keinen eigenen Speicher,
/// der veralten könnte. Chats nur, soweit der User sie freigegeben hat.
/// </summary>
public sealed class MessageContextFinder
{
    private const int MaxMatchingEvents = 12;
    private const int MaxNearEvents = 25;
    private const int MaxThreadMessages = 20;
    private const int MaxChatHits = 15;
    private const int MaxMails = 8;
    private const int MaxTextChars = 300;
    private const int MinTermChars = 3;
    private static readonly TimeSpan CalendarBack = TimeSpan.FromDays(14);
    private static readonly TimeSpan CalendarAhead = TimeSpan.FromDays(180);
    private static readonly TimeSpan NearEvents = TimeSpan.FromDays(10);
    private static readonly TimeSpan ThreadBack = TimeSpan.FromDays(14);
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    private readonly ICalendarProvider _calendar;
    private readonly IReadOnlyList<IChatSearchSource> _chats;
    private readonly MailRepository _mails;
    private readonly TimeZoneInfo _zone;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ILogger<MessageContextFinder> _logger;

    public MessageContextFinder(
        ICalendarProvider calendar,
        IEnumerable<IChatSearchSource> chats,
        MailRepository mails,
        TimeZoneInfo zone,
        Func<DateTimeOffset> clock,
        ILogger<MessageContextFinder> logger)
    {
        _calendar = calendar;
        _chats = chats.ToList();
        _mails = mails;
        _zone = zone;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>null, wenn es nichts zu finden gab.</summary>
    public async Task<MessageContext?> FindAsync(RawSignal signal, IReadOnlyList<string> searchTerms, CancellationToken ct)
    {
        var terms = Words(searchTerms, signal.Sender);
        var sb = new StringBuilder();

        var events = await TryAsync("Kalender", () => EventsAsync(terms, sb, ct)) ?? new Dictionary<string, CalendarEvent>();
        await TryAsync("Chats", () => ChatsAsync(signal, terms, sb, ct));
        if (terms.Count > 0) await TryAsync("Mails", () => MailsAsync(signal, terms, sb, ct));

        return sb.Length == 0 ? null : new MessageContext(sb.ToString(), events);

        async Task<T?> TryAsync<T>(string what, Func<Task<T>> work)
        {
            try
            {
                return await work();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Ohne Kalender oder Chat bleibt immer noch der Rest.
                _logger.LogDebug(ex, "{What} für den Zusammenhang nicht abrufbar.", what);
                return default;
            }
        }
    }

    /// <summary>Einzelne Wörter, damit „Rothenburg ob der Tauber“ auch „Rothenburg“ findet. Ohne den Absender: der träfe alles.</summary>
    private static IReadOnlyList<string> Words(IReadOnlyList<string> terms, string? sender)
    {
        var names = Split(sender ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        return terms.SelectMany(Split)
            .Where(w => w.Length >= MinTermChars && !names.Contains(w))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(6)
            .ToList();

        static string[] Split(string text) =>
            text.Split([' ', ',', ';', '/', '(', ')', '"'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private async Task<Dictionary<string, CalendarEvent>> EventsAsync(IReadOnlyList<string> terms, StringBuilder sb, CancellationToken ct)
    {
        var now = _clock();
        var all = await _calendar.GetEventsAsync(now - CalendarBack, now + CalendarAhead, ct);
        var matching = all
            .Where(e => Mentions(terms, e.Title, e.Location, e.Description))
            // Kommendes zuerst, und von einer Serie nur der nächste Termin.
            .OrderBy(e => e.End <= now).ThenBy(e => e.Start)
            .DistinctBy(e => e.SeriesId ?? e.Id)
            .Take(MaxMatchingEvents)
            .ToList();
        var near = all
            .Where(e => e.End > now && e.Start < now + NearEvents && !matching.Contains(e))
            .OrderBy(e => e.Start)
            .Take(MaxNearEvents)
            .ToList();

        var byKey = new Dictionary<string, CalendarEvent>();
        Append("Termine im Kalender des Users, in denen ein Suchwort vorkommt:", matching);
        Append("Weitere Termine des Users in den nächsten Tagen:", near);
        return byKey;

        void Append(string title, List<CalendarEvent> events)
        {
            if (events.Count == 0) return;
            sb.AppendLine(title);
            foreach (var e in events)
            {
                var key = $"K{byKey.Count + 1}";
                byKey[key] = e;
                sb.Append($"- {key}: {Clean(e.Title)}, {When(e, _zone)}");
                if (!string.IsNullOrWhiteSpace(e.Location)) sb.Append($", Ort: {Clean(e.Location)}");
                sb.AppendLine();
            }
            sb.AppendLine();
        }
    }

    private async Task<bool> ChatsAsync(RawSignal signal, IReadOnlyList<string> terms, StringBuilder sb, CancellationToken ct)
    {
        var thread = new List<ChatSearchHit>();
        var related = new List<ChatSearchHit>();
        var chat = signal.Metadata?.GetValueOrDefault("chatName") ?? signal.Sender;
        foreach (var source in _chats)
        {
            try
            {
                if (source.Source == signal.Source && !string.IsNullOrWhiteSpace(chat))
                {
                    thread.AddRange((await source.SearchAsync(
                        new ChatSearchQuery([], chat, signal.ReceivedAt - ThreadBack, null, MaxThreadMessages), ct)).Hits);
                }
                if (terms.Count > 0)
                {
                    related.AddRange((await source.SearchAsync(new ChatSearchQuery(terms, null, null, null, MaxChatHits), ct)).Hits);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "Chat-Verlauf aus {Source} nicht abrufbar.", source.Source);
            }
        }

        // Die Nachricht selbst steht schon in der Frage.
        bool IsSignal(ChatSearchHit h) => !h.FromMe && h.Text == signal.Text;
        Append("Letzte Nachrichten im selben Chat:", thread.Where(h => !IsSignal(h)).ToList());
        Append("Frühere Nachrichten mit einem Suchwort:", related.Where(h => !IsSignal(h) && !thread.Contains(h)).ToList());
        return true;

        void Append(string title, List<ChatSearchHit> hits)
        {
            if (hits.Count == 0) return;
            sb.AppendLine(title);
            foreach (var h in hits.OrderBy(h => h.SentAt))
            {
                sb.AppendLine($"- {Day(h.SentAt)}, Chat „{Clean(h.Chat)}“, {(h.FromMe ? "User selbst" : Clean(h.Sender ?? "?"))}: {Clean(h.Text)}");
            }
            sb.AppendLine();
        }
    }

    private async Task<bool> MailsAsync(RawSignal signal, IReadOnlyList<string> terms, StringBuilder sb, CancellationToken ct)
    {
        var own = signal.Metadata?.GetValueOrDefault("messageId")?.Trim('<', '>');
        var hits = (await _mails.ListAllAsync(ct))
            .Where(m => !m.Automated && (own is null || m.MessageId != own) && Mentions(terms, m.Subject, m.Snippet))
            .TakeLast(MaxMails)
            .ToList();
        if (hits.Count == 0) return false;
        sb.AppendLine("Mails mit einem Suchwort:");
        foreach (var m in hits)
        {
            var from = m.Direction == MailDirection.Out ? "User selbst" : Clean(m.FromName.Length > 0 ? m.FromName : m.FromAddress);
            sb.AppendLine($"- {Day(m.ReceivedAt)}, {from}: {Clean(m.Subject)} – {Clean(m.Snippet)}");
        }
        sb.AppendLine();
        return true;
    }

    private static bool Mentions(IReadOnlyList<string> terms, params string?[] texts) =>
        terms.Any(t => texts.Any(x => x?.Contains(t, StringComparison.OrdinalIgnoreCase) == true));

    private string Day(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, _zone).ToString("ddd dd.MM.yyyy HH:mm", De);

    /// <summary>„Freitag, 15. Januar bis Sonntag, 17. Januar“ oder „Freitag, 15. Januar, 18:00 bis 20:00 Uhr“.</summary>
    internal static string When(CalendarEvent e, TimeZoneInfo zone)
    {
        var start = TimeZoneInfo.ConvertTime(e.Start, zone);
        // Das Ende ganztägiger Termine ist der Beginn des Folgetags.
        var end = TimeZoneInfo.ConvertTime(e.IsAllDay && e.End > e.Start ? e.End.AddMinutes(-1) : e.End, zone);
        var sameDay = start.Date == end.Date;
        string Date(DateTimeOffset d) => d.ToString("dddd, d. MMMM", De);
        if (e.IsAllDay) return sameDay ? $"{Date(start)}, ganztägig" : $"{Date(start)} bis {Date(end)}";
        return sameDay
            ? $"{Date(start)}, {start:HH:mm} bis {end:HH:mm} Uhr"
            : $"{Date(start)}, {start:HH:mm} Uhr bis {Date(end)}, {end:HH:mm} Uhr";
    }

    /// <summary>Einzeilig, gekürzt und ohne spitze Klammern, damit niemand aus dem Datenblock ausbricht.</summary>
    private static string Clean(string text)
    {
        var line = string.Join(' ', text.Split(default(char[]), StringSplitOptions.RemoveEmptyEntries)).Replace('<', '‹').Replace('>', '›');
        return line.Length > MaxTextChars ? line[..MaxTextChars] + "…" : line;
    }
}
