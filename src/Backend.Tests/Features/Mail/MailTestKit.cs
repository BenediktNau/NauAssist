using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.Chat;
using NauAssist.Backend.Features.Events;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Mail;
using NauAssist.Backend.Features.Mail.Rules;
using NauAssist.Backend.Features.WatchJobs.Notify;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Mail;

/// <summary>Verdrahtet den Mail-Assistenten gegen temporäre SQLite + Fakes.</summary>
internal sealed class MailTestKit : IDisposable
{
    public static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    /// <summary>Mittwoch, 12:00 Uhr Berliner Zeit — innerhalb des Hinweis-Fensters.</summary>
    public static readonly DateTimeOffset Noon = DateTimeOffset.Parse("2026-06-24T10:00:00Z");

    public TempSqliteDb Db { get; } = new();
    public UserContextHolder User { get; } = new();
    public FakeMailGateway Gateway { get; } = new();
    public FakeMailSender Sender { get; } = new();
    public FakeLlmClient Llm { get; } = new();
    public RecordingChannel Channel { get; } = new();
    public ProactiveEventBroker Broker { get; } = new();
    public MailOptions Options { get; } = new() { Enabled = true, NudgeChannels = ["webpush"] };
    public DateTimeOffset Now { get; set; } = Noon;

    public SourceAccountRepository Accounts { get; }
    public MailRepository Mails { get; }
    public MailDeletionRepository Deletions { get; }
    public MessageRepository Messages { get; }
    public UnansweredMailNudger Nudger { get; }
    public MailAssistant Assistant { get; }
    public MailRuleRepository Rules { get; }
    public MailRuleEngine RuleEngine { get; }
    public ChatTurnContext Turn { get; private set; } = new();
    public Func<DateTimeOffset> Clock => () => Now;

    public MailTestKit()
    {
        Accounts = new SourceAccountRepository(Db.AppDb, User);
        Mails = new MailRepository(Db.AppDb, User);
        Deletions = new MailDeletionRepository(Db.AppDb, User);
        Messages = new MessageRepository(Db.AppDb, User);
        var options = Microsoft.Extensions.Options.Options.Create(Options);
        Nudger = new UnansweredMailNudger(
            Mails, Messages, Broker, [Channel], User, options, Berlin, NullLogger<UnansweredMailNudger>.Instance);
        Rules = new MailRuleRepository(Db.AppDb, User);
        RuleEngine = new MailRuleEngine(Accounts, Gateway, Mails, Rules, Gateway, Sender, NullLogger<MailRuleEngine>.Instance);
        Assistant = new MailAssistant(
            Accounts, Gateway, Mails, RuleEngine,
            new MailTriageClassifier(Llm, NullLogger<MailTriageClassifier>.Instance),
            Nudger, options, Clock, NullLogger<MailAssistant>.Instance);
    }

    public Task<SourceAccount> AddAccountAsync(string name = "Postfach") => Accounts.AddAsync(
        "imap", name,
        """{"imapHost":"mail.example.org","smtpHost":"mail.example.org","username":"me@example.org","password":"x"}""",
        [], Now, CancellationToken.None);

    public void QueueTriage(string importance, bool needsReply) => Llm.QueueResponse(new TextDeltaChunk(
        $$"""{"importance":"{{importance}}","needsReply":{{(needsReply ? "true" : "false")}},"reason":"Test"}"""));

    /// <summary>Beginnt einen neuen Chat-Zug: User-Nachricht speichern, Zug-Kontext wie der SendMessageHandler setzen.</summary>
    public async Task UserSaysAsync(string text)
    {
        await Messages.AddAsync(
            new Message(0, ChatSessions.Default, MessageRole.User, text, null, false, Now), CancellationToken.None);
        Turn = new ChatTurnContext();
        Turn.Begin(Now);
    }

    public void Dispose() => Db.Dispose();

    public sealed class RecordingChannel : INotificationChannel
    {
        public List<WatchNotification> Sent { get; } = [];
        public string Name => "webpush";

        public Task<bool> SendAsync(WatchNotification notification, CancellationToken ct)
        {
            Sent.Add(notification);
            return Task.FromResult(true);
        }
    }
}
