using AwesomeAssertions;
using NauAssist.Backend.Features.Chat;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Mail;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Mail;

public sealed class MailAssistantTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    [Fact]
    public async Task Run_TriagesNewMail_AndSkipsLlmForAutomatedMail()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Angebot bis Freitag?", kit.Now.AddHours(-2));
        kit.Gateway.Add(FakeMailGateway.InboxName, 2, "Newsletter", kit.Now.AddHours(-1), automated: true);
        kit.QueueTriage("high", needsReply: true);

        var result = await kit.Assistant.RunAsync(Ct);

        result.NewMails.Should().Be(2);
        result.Triaged.Should().Be(2);
        kit.Llm.CapturedCalls.Should().HaveCount(1, "die Automail braucht keinen LLM-Aufruf");

        var open = await kit.Mails.ListUnansweredAsync(importantOnly: true, Ct);
        open.Should().ContainSingle().Which.Subject.Should().Be("Angebot bis Freitag?");
    }

    [Fact]
    public async Task Run_NudgesOnce_WhenImportantMailIsUnansweredPastThreshold()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Vertrag prüfen", kit.Now.AddHours(-30));
        kit.QueueTriage("high", needsReply: true);

        var first = await kit.Assistant.RunAsync(Ct);
        var second = await kit.Assistant.RunAsync(Ct);

        first.Nudged.Should().Be(1);
        second.Nudged.Should().Be(0, "jede Mail löst höchstens einen Hinweis aus");
        kit.Channel.Sent.Should().ContainSingle().Which.Body.Should().Contain("Vertrag prüfen");

        var chat = await kit.Messages.GetRecentAsync(ChatSessions.Default, 10, Ct);
        chat.Should().ContainSingle();
        chat[0].Role.Should().Be(MessageRole.Assistant);
        chat[0].Content.Should().Contain("Vertrag prüfen").And.Contain("seit 1 Tag");
    }

    [Fact]
    public async Task Run_DoesNotNudge_BeforeThreshold_OrForNormalImportance()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Frisch und wichtig", kit.Now.AddHours(-3));
        kit.Gateway.Add(FakeMailGateway.InboxName, 2, "Alt, aber unwichtig", kit.Now.AddHours(-40));
        kit.QueueTriage("high", needsReply: true);   // neueste zuerst: UID 1
        kit.QueueTriage("normal", needsReply: true); // UID 2

        var result = await kit.Assistant.RunAsync(Ct);

        result.Nudged.Should().Be(0);
        kit.Channel.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Run_LeavesMailPending_WhenClassificationIsIncomplete()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Angebot bis Freitag?", kit.Now.AddHours(-2));
        kit.Llm.QueueResponse(new TextDeltaChunk("""{"importance":"high"}"""));
        kit.QueueTriage("high", needsReply: true);

        var first = await kit.Assistant.RunAsync(Ct);
        var second = await kit.Assistant.RunAsync(Ct);

        first.Triaged.Should().Be(0, "ohne needsReply ist die Antwort keine Einstufung");
        second.Triaged.Should().Be(1, "der nächste Durchlauf versucht es erneut");
    }

    [Fact]
    public async Task Run_IgnoresMirroredMail_OfDisabledAccount()
    {
        using var kit = new MailTestKit();
        var account = await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Vertrag prüfen", kit.Now.AddHours(-30));
        kit.QueueTriage("high", needsReply: true);
        kit.Options.NudgeAfterHours = 48;
        await kit.Assistant.RunAsync(Ct);
        (await kit.Mails.ListUnansweredAsync(importantOnly: true, Ct)).Should().ContainSingle();

        await kit.Accounts.UpdateAsync(account.Id, null, null, null, enabled: false, kit.Now, Ct);
        kit.Options.NudgeAfterHours = 24;
        var result = await kit.Assistant.RunAsync(Ct);

        result.Nudged.Should().Be(0, "ein deaktiviertes Postfach löst keine Hinweise mehr aus");
        (await kit.Mails.ListUnansweredAsync(importantOnly: true, Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Run_DoesNotNudge_OutsideTimeWindow()
    {
        using var kit = new MailTestKit();
        kit.Now = DateTimeOffset.Parse("2026-06-24T01:00:00Z"); // 03:00 Berlin
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Vertrag prüfen", kit.Now.AddHours(-30));
        kit.QueueTriage("high", needsReply: true);

        (await kit.Assistant.RunAsync(Ct)).Nudged.Should().Be(0);

        kit.Now = MailTestKit.Noon;
        (await kit.Assistant.RunAsync(Ct)).Nudged.Should().Be(1, "der Hinweis wird im Zeitfenster nachgeholt");
    }

    [Fact]
    public async Task Run_DetectsReplyFromSentFolder_AndDoesNotNudge()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Vertrag prüfen", kit.Now.AddHours(-30), messageId: "q1@example.org");
        kit.QueueTriage("high", needsReply: true);
        await kit.Assistant.RunAsync(Ct); // Hinweis geht raus

        var open = await kit.Mails.ListUnansweredAsync(false, Ct);
        open.Should().ContainSingle();

        kit.Gateway.Add(FakeMailGateway.SentName, 7, "Re: Vertrag prüfen", kit.Now.AddHours(-1),
            from: "me@example.org", inReplyTo: "q1@example.org");
        var result = await kit.Assistant.RunAsync(Ct);

        result.RepliesDetected.Should().Be(1);
        (await kit.Mails.ListUnansweredAsync(false, Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Run_TreatsAnsweredFlagAndReferencesAsReply_WithoutLlm()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Per Flag beantwortet", kit.Now.AddHours(-30), answered: true);
        kit.Gateway.Add(FakeMailGateway.InboxName, 2, "Per References beantwortet", kit.Now.AddHours(-30), messageId: "q2@example.org");
        kit.Gateway.Add(FakeMailGateway.SentName, 9, "Re: …", kit.Now.AddHours(-2),
            from: "me@example.org", inReplyTo: "other@example.org", references: ["q2@example.org", "other@example.org"]);

        var result = await kit.Assistant.RunAsync(Ct);

        result.RepliesDetected.Should().Be(2);
        kit.Llm.CapturedCalls.Should().BeEmpty("beantwortete Mails brauchen keine Einstufung");
        (await kit.Mails.ListUnansweredAsync(false, Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Run_RemovesMailsThatLeftTheInbox_AndKeepsTriageOfTheRest()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        var gone = kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Wird wegsortiert", kit.Now.AddHours(-5));
        kit.Gateway.Add(FakeMailGateway.InboxName, 2, "Bleibt", kit.Now.AddHours(-4));
        kit.QueueTriage("high", needsReply: true);
        kit.QueueTriage("high", needsReply: true);
        await kit.Assistant.RunAsync(Ct);

        kit.Gateway.Folders[FakeMailGateway.InboxName].Remove(gone);
        await kit.Assistant.RunAsync(Ct);

        var all = await kit.Mails.ListAllAsync(Ct);
        all.Should().ContainSingle().Which.Subject.Should().Be("Bleibt");
        all[0].Importance.Should().Be(MailImportance.High, "ein erneuter Abgleich darf die Einstufung nicht verwerfen");
        kit.Llm.CapturedCalls.Should().HaveCount(2);
    }

    [Fact]
    public async Task Run_KeepsMirror_WhenFetchFails()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Vertrag prüfen", kit.Now.AddHours(-2));
        kit.QueueTriage("high", needsReply: true);
        await kit.Assistant.RunAsync(Ct);

        kit.Gateway.FailFetch = true;
        var result = await kit.Assistant.RunAsync(Ct);

        result.Errors.Should().Be(1);
        (await kit.Mails.ListAllAsync(Ct)).Should().ContainSingle();
    }

    [Fact]
    public async Task Run_LeavesMailUntriaged_WhenLlmAnswerIsUnusable()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Vertrag prüfen", kit.Now.AddHours(-2));
        kit.Llm.QueueResponse(new NauAssist.Backend.Features.Infrastructure.Llm.TextDeltaChunk("keine Ahnung"));

        (await kit.Assistant.RunAsync(Ct)).Triaged.Should().Be(0);

        kit.QueueTriage("low", needsReply: false);
        (await kit.Assistant.RunAsync(Ct)).Triaged.Should().Be(1, "der nächste Tick versucht es erneut");
    }

    [Fact]
    public async Task Mirror_IsSeparatedPerUser()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Vertrag prüfen", kit.Now.AddHours(-2));
        kit.QueueTriage("high", needsReply: true);
        await kit.Assistant.RunAsync(Ct);

        kit.User.Set("anderer-user");

        (await kit.Mails.ListAllAsync(Ct)).Should().BeEmpty();
        (await kit.Mails.ListUnansweredAsync(false, Ct)).Should().BeEmpty();
    }
}
