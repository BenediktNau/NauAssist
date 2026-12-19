using AwesomeAssertions;
using MailKit;
using MimeKit;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;

namespace NauAssist.Backend.Tests.Features.AutonomousAgent;

public sealed class ImapObserverTests
{
    private static ImapCredentials Creds(string username, string? fromAddress = null) => new()
    {
        ImapHost = "imap.example.org",
        SmtpHost = "smtp.example.org",
        Username = username,
        Password = "geheim",
        FromAddress = fromAddress,
    };

    private static MimeMessage MailFrom(string address)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Absender", address));
        message.Subject = "AW: Termin";
        message.Body = new TextPart("plain") { Text = "Passt Dienstag um 10 Uhr?" };
        return message;
    }

    [Fact]
    public void OnlyNewerThan_DropsLatestMail_ThatImapReturnsAgainForOpenRange()
    {
        // „UID 43:*“ liefert bei höchster UID 42 trotzdem die 42 zurück.
        var hits = new[] { new UniqueId(42) };

        ImapObserver.OnlyNewerThan(hits, lastUid: 42).Should().BeEmpty();
    }

    [Fact]
    public void OnlyNewerThan_KeepsMailsAfterCursor()
    {
        var hits = new[] { new UniqueId(42), new UniqueId(43), new UniqueId(44) };

        ImapObserver.OnlyNewerThan(hits, lastUid: 42)
            .Select(u => u.Id)
            .Should().Equal(43u, 44u);
    }

    [Fact]
    public void IsOwnMessage_True_WhenSenderIsAccountUsername_IgnoringCase()
    {
        ImapObserver.IsOwnMessage(MailFrom("Ich@Example.org"), Creds("ich@example.org"))
            .Should().BeTrue();
    }

    [Fact]
    public void IsOwnMessage_True_WhenSenderIsConfiguredFromAddress()
    {
        ImapObserver.IsOwnMessage(MailFrom("alias@example.org"), Creds("login", "alias@example.org"))
            .Should().BeTrue();
    }

    [Fact]
    public void IsOwnMessage_False_ForOtherSenders()
    {
        ImapObserver.IsOwnMessage(MailFrom("christoph@example.org"), Creds("ich@example.org"))
            .Should().BeFalse();
    }
}
