using System.Text.Json;
using AwesomeAssertions;
using NauAssist.Backend.Features.Agent;
using NauAssist.Backend.Features.Mail;
using NauAssist.Backend.Features.Mail.Tools;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Mail;

public sealed class MailToolsTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static Task<JsonElement> Call(ITool tool, object args) =>
        tool.ExecuteAsync(JsonSerializer.SerializeToElement(args), Ct);

    private static ProposeMailDeletionTool Propose(MailTestKit kit) =>
        new(kit.Accounts, kit.Gateway, kit.Deletions, kit.Clock);

    private static ExecuteMailDeletionTool Execute(MailTestKit kit) =>
        new(kit.Accounts, kit.Gateway, kit.Deletions, kit.Mails, kit.Turn, kit.Clock);

    private static RestoreMailTool Restore(MailTestKit kit) =>
        new(kit.Accounts, kit.Gateway, kit.Deletions, kit.Clock);

    [Fact]
    public async Task Deletion_IsRefused_InTheSameTurnAsTheProposal()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 5, "Alte Werbung", kit.Now.AddDays(-3));
        await kit.UserSaysAsync("Räum mal mein Postfach auf");

        kit.Now = kit.Now.AddSeconds(5);
        var proposal = await Call(Propose(kit), new { mails = new[] { new { folder = "inbox", uid = 5 } } });
        proposal.GetProperty("ok").GetBoolean().Should().BeTrue();
        var requestId = proposal.GetProperty("request_id").GetInt64();

        kit.Now = kit.Now.AddSeconds(5);
        var result = await Call(Execute(kit), new { request_id = requestId });

        result.GetProperty("ok").GetBoolean().Should().BeFalse();
        result.GetProperty("error").GetString().Should().Contain("Freigabe fehlt");
        kit.Gateway.Folders[FakeMailGateway.InboxName].Should().ContainSingle("ohne Freigabe wird nichts bewegt");
        kit.Gateway.Folders[FakeMailGateway.TrashName].Should().BeEmpty();
    }

    [Fact]
    public async Task Deletion_IsRefused_WhenOnlyAnotherTurnsMessageArrivedAfterTheProposal()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 5, "Alte Werbung", kit.Now.AddDays(-3));
        await kit.UserSaysAsync("Räum mal mein Postfach auf");
        var proposingTurn = Execute(kit);

        kit.Now = kit.Now.AddSeconds(5);
        var proposal = await Call(Propose(kit), new { mails = new[] { new { folder = "inbox", uid = 5 } } });

        // Parallel trifft eine weitere Nachricht ein (anderer Request) — der vorschlagende Zug läuft noch.
        kit.Now = kit.Now.AddSeconds(5);
        await kit.UserSaysAsync("Wie wird das Wetter?");
        var result = await Call(proposingTurn, new { request_id = proposal.GetProperty("request_id").GetInt64() });

        result.GetProperty("ok").GetBoolean().Should().BeFalse("eine fremde Nachricht gibt den eigenen Vorschlag nicht frei");
        result.GetProperty("error").GetString().Should().Contain("Freigabe fehlt");
        kit.Gateway.Folders[FakeMailGateway.TrashName].Should().BeEmpty();
    }

    [Fact]
    public async Task Deletion_SkipsMail_WhenAnotherMailNowHasTheProposedUid()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 5, "Alte Werbung", kit.Now.AddDays(-3), messageId: "alt@example.org");
        await kit.UserSaysAsync("Räum mal auf");
        kit.Now = kit.Now.AddSeconds(5);
        var proposal = await Call(Propose(kit), new { mails = new[] { new { folder = "inbox", uid = 5 } } });

        // Postfach wurde neu aufgebaut: dieselbe UID zeigt jetzt auf eine andere Mail.
        kit.Gateway.Folders[FakeMailGateway.InboxName].Clear();
        kit.Gateway.Add(FakeMailGateway.InboxName, 5, "Vertrag vom Chef", kit.Now, messageId: "wichtig@example.org");

        kit.Now = kit.Now.AddMinutes(1);
        await kit.UserSaysAsync("Ja, bitte löschen");
        var result = await Call(Execute(kit), new { request_id = proposal.GetProperty("request_id").GetInt64() });

        result.GetProperty("ok").GetBoolean().Should().BeFalse();
        result.GetProperty("failed").GetArrayLength().Should().Be(1);
        kit.Gateway.Folders[FakeMailGateway.TrashName].Should().BeEmpty();
        kit.Gateway.Folders[FakeMailGateway.InboxName].Should().ContainSingle().Which.Subject.Should().Be("Vertrag vom Chef");
    }

    [Fact]
    public async Task Deletion_IsRefused_WithoutAnyUserMessage()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 5, "Alte Werbung", kit.Now.AddDays(-3));

        var proposal = await Call(Propose(kit), new { mails = new[] { new { folder = "inbox", uid = 5 } } });
        var result = await Call(Execute(kit), new { request_id = proposal.GetProperty("request_id").GetInt64() });

        result.GetProperty("ok").GetBoolean().Should().BeFalse();
        kit.Gateway.Folders[FakeMailGateway.TrashName].Should().BeEmpty();
    }

    [Fact]
    public async Task Deletion_MovesToTrash_AfterUserReplied_AndCanBeRestoredToOriginalFolder()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Folders["Projekte"] = [];
        kit.Gateway.Add("Projekte", 5, "Protokoll März", kit.Now.AddDays(-3), messageId: "p5@example.org");
        await kit.UserSaysAsync("Räum mal auf");

        kit.Now = kit.Now.AddSeconds(5);
        var proposal = await Call(Propose(kit), new { mails = new[] { new { folder = "Projekte", uid = 5 } }, reason = "alt" });
        var requestId = proposal.GetProperty("request_id").GetInt64();

        kit.Now = kit.Now.AddMinutes(1);
        await kit.UserSaysAsync("Ja, bitte löschen");
        kit.Now = kit.Now.AddSeconds(5);
        var executed = await Call(Execute(kit), new { request_id = requestId });

        executed.GetProperty("ok").GetBoolean().Should().BeTrue();
        kit.Gateway.Folders["Projekte"].Should().BeEmpty();
        var inTrash = kit.Gateway.Folders[FakeMailGateway.TrashName].Should().ContainSingle().Subject;
        inTrash.Subject.Should().Be("Protokoll März", "die Mail ist im Papierkorb, nicht endgültig gelöscht");

        // Derselbe Antrag lässt sich nicht ein zweites Mal ausführen.
        (await Call(Execute(kit), new { request_id = requestId })).GetProperty("ok").GetBoolean().Should().BeFalse();

        var restored = await Call(Restore(kit), new { uid = inTrash.Uid });
        restored.GetProperty("ok").GetBoolean().Should().BeTrue();
        restored.GetProperty("restored_to").GetString().Should().Be("Projekte");
        kit.Gateway.Folders[FakeMailGateway.TrashName].Should().BeEmpty();
        kit.Gateway.Folders["Projekte"].Should().ContainSingle();
    }

    [Fact]
    public async Task Deletion_IsRefused_WhenRequestExpired()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 5, "Alte Werbung", kit.Now.AddDays(-3));
        var proposal = await Call(Propose(kit), new { mails = new[] { new { folder = "inbox", uid = 5 } } });

        kit.Now = kit.Now.AddHours(25);
        await kit.UserSaysAsync("Ja");
        kit.Now = kit.Now.AddSeconds(5);
        var result = await Call(Execute(kit), new { request_id = proposal.GetProperty("request_id").GetInt64() });

        result.GetProperty("ok").GetBoolean().Should().BeFalse();
        result.GetProperty("error").GetString().Should().Contain("abgelaufen");
        kit.Gateway.Folders[FakeMailGateway.TrashName].Should().BeEmpty();
    }

    [Fact]
    public async Task Restore_FallsBackToInbox_ForMailTrashedOutsideTheAssistant()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.TrashName, 8, "Versehentlich gelöscht", kit.Now.AddDays(-1));

        var restored = await Call(Restore(kit), new { uid = 8 });

        restored.GetProperty("restored_to").GetString().Should().Be(FakeMailGateway.InboxName);
        kit.Gateway.Folders[FakeMailGateway.InboxName].Should().ContainSingle();
    }

    [Fact]
    public async Task MoveMail_RefusesTrashAsTarget()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 5, "Alte Werbung", kit.Now.AddDays(-3));
        var tool = new MoveMailTool(kit.Accounts, kit.Gateway, kit.Mails);

        foreach (var target in new[] { "trash", "Trash" })
        {
            var result = await Call(tool, new { folder = "inbox", uid = 5, target_folder = target });
            result.GetProperty("ok").GetBoolean().Should().BeFalse();
            result.GetProperty("error").GetString().Should().Contain("Lösch-Freigabe");
        }
        kit.Gateway.Folders[FakeMailGateway.InboxName].Should().ContainSingle();
    }

    [Fact]
    public async Task MoveMail_ArchivesAndDropsMailFromOpenList()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 5, "Rückfrage", kit.Now.AddHours(-2));
        kit.QueueTriage("high", needsReply: true);
        await kit.Assistant.RunAsync(Ct);
        var tool = new MoveMailTool(kit.Accounts, kit.Gateway, kit.Mails);

        var result = await Call(tool, new { folder = "INBOX", uid = 5, target_folder = "archive" });

        result.GetProperty("ok").GetBoolean().Should().BeTrue();
        kit.Gateway.Folders[FakeMailGateway.ArchiveName].Should().ContainSingle();
        (await kit.Mails.ListUnansweredAsync(false, Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task ListUnanswered_ThenDismiss_RemovesMailFromList()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 5, "Rückfrage", kit.Now.AddHours(-2));
        kit.QueueTriage("high", needsReply: true);
        await kit.Assistant.RunAsync(Ct);

        var list = new ListUnansweredMailsTool(kit.Accounts, kit.Mails, kit.Turn);
        var listed = (await Call(list, new { })).GetProperty("mails");
        listed.GetArrayLength().Should().Be(1);
        var mail = listed[0];

        var dismiss = new DismissMailReminderTool(kit.Accounts, kit.Mails, kit.Clock);
        var result = await Call(dismiss, new
        {
            account_id = mail.GetProperty("account_id").GetInt64(),
            folder = mail.GetProperty("folder").GetString(),
            uid = mail.GetProperty("uid").GetUInt32(),
        });

        result.GetProperty("ok").GetBoolean().Should().BeTrue();
        (await Call(list, new { })).GetProperty("mails").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Tools_ReportMissingMailbox_InsteadOfThrowing()
    {
        using var kit = new MailTestKit();
        var tool = new SearchMailTool(kit.Accounts, kit.Gateway, kit.Turn);

        var result = await Call(tool, new { query = "x" });

        result.GetProperty("ok").GetBoolean().Should().BeFalse();
        result.GetProperty("error").GetString().Should().Contain("kein Mail-Postfach");
    }

    [Fact]
    public void OperatingRules_ContainMailRules_OnlyWhenMailToolsAreRegistered()
    {
        AgentOperatingRules.Compose(["search_mail"]).Should().Contain("propose_mail_deletion");
        AgentOperatingRules.Compose(["create_event"]).Should().NotContain("propose_mail_deletion");
    }
}
