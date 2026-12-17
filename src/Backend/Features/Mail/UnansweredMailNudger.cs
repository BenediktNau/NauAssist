using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Chat;
using NauAssist.Backend.Features.Events;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.WatchJobs.Notify;

namespace NauAssist.Backend.Features.Mail;

/// <summary>
/// Meldet wichtige Mails, die seit <see cref="MailOptions.NudgeAfterHours"/> unbeantwortet sind:
/// eine gesammelte proaktive Chat-Nachricht, Live-Event für die offene PWA und Push.
/// Jede Mail löst höchstens einen Hinweis aus; außerhalb des Zeitfensters wird nichts gesendet.
/// </summary>
public sealed class UnansweredMailNudger
{
    private const int MaxListed = 5;

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly MailRepository _mails;
    private readonly MessageRepository _messages;
    private readonly ProactiveEventBroker _broker;
    private readonly IReadOnlyList<INotificationChannel> _channels;
    private readonly IUserContext _user;
    private readonly MailOptions _options;
    private readonly TimeZoneInfo _zone;
    private readonly ILogger<UnansweredMailNudger> _logger;

    public UnansweredMailNudger(
        MailRepository mails,
        MessageRepository messages,
        ProactiveEventBroker broker,
        IEnumerable<INotificationChannel> channels,
        IUserContext user,
        IOptions<MailOptions> options,
        TimeZoneInfo zone,
        ILogger<UnansweredMailNudger> logger)
    {
        _mails = mails;
        _messages = messages;
        _broker = broker;
        _channels = channels.ToList();
        _user = user;
        _options = options.Value;
        _zone = zone;
        _logger = logger;
    }

    /// <summary>Liefert die Anzahl der Mails, auf die hingewiesen wurde.</summary>
    public async Task<int> RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        var localHour = TimeZoneInfo.ConvertTime(now, _zone).Hour;
        if (localHour < _options.NudgeWindowStartHour || localHour >= _options.NudgeWindowEndHour)
        {
            return 0;
        }

        var due = await _mails.ListDueNudgesAsync(now.AddHours(-_options.NudgeAfterHours), ct);
        if (due.Count == 0) return 0;

        var body = BuildBody(due, now);
        var saved = await _messages.AddAsync(
            new Message(0, ChatSessions.Default, MessageRole.Assistant, body, null, false, now), ct);

        // Erst markieren, dann senden: lieber ein verlorener Push als doppelte Hinweise.
        await _mails.MarkNudgedAsync(due.Select(m => m.Id).ToList(), now, ct);

        _broker.Publish(_user.UserId, new ProactiveEvent(
            "chat_message", JsonSerializer.Serialize(new { messageId = saved.Id }, JsonOpts)));

        var notification = new WatchNotification(
            Title: due.Count == 1 ? "Unbeantwortete Mail" : $"{due.Count} unbeantwortete Mails",
            Body: due.Count == 1
                ? $"{Sender(due[0])}: {due[0].Subject}"
                : string.Join(" · ", due.Take(3).Select(Sender)),
            Url: "/chat",
            Tag: "mail-unanswered");

        foreach (var name in _options.NudgeChannels)
        {
            var channel = _channels.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
            if (channel is null) continue;
            try
            {
                await channel.SendAsync(notification, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Mail-Hinweis: Kanal '{Channel}' fehlgeschlagen.", name);
            }
        }

        return due.Count;
    }

    private static string BuildBody(IReadOnlyList<MailMessage> due, DateTimeOffset now)
    {
        var sb = new StringBuilder();
        sb.Append(due.Count == 1
            ? "📬 Eine wichtige Mail wartet noch auf deine Antwort:"
            : $"📬 {due.Count} wichtige Mails warten noch auf deine Antwort:");

        foreach (var mail in due.Take(MaxListed))
        {
            var days = (int)Math.Floor((now - mail.ReceivedAt).TotalDays);
            var age = days >= 1 ? $"seit {days} Tag{(days == 1 ? "" : "en")}" : "seit heute";
            sb.Append("\n• ").Append(Sender(mail)).Append(" — „").Append(mail.Subject).Append("“ (").Append(age).Append(')');
        }
        if (due.Count > MaxListed)
        {
            sb.Append("\n… und ").Append(due.Count - MaxListed).Append(" weitere.");
        }
        sb.Append("\nSag Bescheid, wenn ich einen Antwortentwurf schreiben oder eine davon abhaken soll.");
        return sb.ToString();
    }

    private static string Sender(MailMessage mail) =>
        string.IsNullOrWhiteSpace(mail.FromName) ? mail.FromAddress : mail.FromName;
}
