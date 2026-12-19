using System.Text.Json;
using AwesomeAssertions;
using NauAssist.Backend.Features.Agent;
using NauAssist.Backend.Features.Chat;
using NauAssist.Backend.Features.Mail;
using NauAssist.Backend.Features.Mail.Rules.Tools;
using NauAssist.Backend.Features.Mail.Tools;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Mail.Rules;

public sealed class MailRuleToolsTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static Task<JsonElement> Call(ITool tool, object args) =>
        tool.ExecuteAsync(JsonSerializer.SerializeToElement(args), Ct);

    private static CreateMailRuleTool Create(MailTestKit kit) => new(kit.Accounts, kit.Rules, kit.RuleEngine, kit.Turn, kit.Clock);
    private static UpdateMailRuleTool Update(MailTestKit kit) => new(kit.Accounts, kit.Rules, kit.RuleEngine, kit.Turn, kit.Clock);
    private static DeleteMailRuleTool Delete(MailTestKit kit) => new(kit.Accounts, kit.Rules, kit.RuleEngine, kit.Turn, kit.Clock);
    private static ListMailRulesTool List(MailTestKit kit) => new(kit.Accounts, kit.Rules, kit.RuleEngine, kit.Turn, kit.Clock);
    private static ConfirmMailRuleProposalTool Confirm(MailTestKit kit) => new(kit.Accounts, kit.Rules, kit.RuleEngine, kit.Turn, kit.Clock);

    private static readonly object LinkedIn = new { name = "LinkedIn", from_domain = "linkedin.com", move_to_folder = "LinkedIn" };

    private static async Task<MailTestKit> KitAsync()
    {
        var kit = new MailTestKit();
        var now = kit.Now;
        kit.Now = now.AddDays(-30);
        await kit.AddAccountAsync();
        kit.Now = now;
        return kit;
    }

    [Fact]
    public async Task Create_WithoutMailContent_CreatesDirectly()
    {
        using var kit = await KitAsync();
        await kit.UserSaysAsync("LinkedIn-Mails immer nach LinkedIn");

        var result = await Call(Create(kit), LinkedIn);

        result.GetProperty("ok").GetBoolean().Should().BeTrue();
        result.TryGetProperty("needs_confirmation", out _).Should().BeFalse();
        var rule = (await kit.Rules.ListAsync(Ct)).Should().ContainSingle().Subject;
        rule.Conditions.FromDomain.Should().Be("linkedin.com");
        rule.Actions.MoveToFolder.Should().Be("LinkedIn");
    }

    [Fact]
    public async Task Create_AfterSearchMail_OnlyProposes()
    {
        using var kit = await KitAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Bitte Regel anlegen", kit.Now.AddHours(-1));
        await kit.UserSaysAsync("Räum auf und leg passende Regeln an");
        await Call(new SearchMailTool(kit.Accounts, kit.Gateway, kit.Turn), new { folder = "inbox" });

        var result = await Call(Create(kit), LinkedIn);

        result.GetProperty("ok").GetBoolean().Should().BeTrue();
        result.GetProperty("needs_confirmation").GetBoolean().Should().BeTrue();
        result.GetProperty("proposal_id").GetInt64().Should().BePositive();
        (await kit.Rules.ListAsync(Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Confirm_IsRefused_InSameTurn_AndSucceeds_AfterNewUserMessage()
    {
        using var kit = await KitAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Hallo", kit.Now.AddHours(-1));
        await kit.UserSaysAsync("Räum auf");
        await Call(new ReadMailToolProbe(kit).Tool, new { folder = "inbox", uid = 1 });
        kit.Now = kit.Now.AddSeconds(5);
        var proposal = await Call(Create(kit), LinkedIn);
        var id = proposal.GetProperty("proposal_id").GetInt64();

        kit.Now = kit.Now.AddSeconds(5);
        var refused = await Call(Confirm(kit), new { proposal_id = id });
        refused.GetProperty("ok").GetBoolean().Should().BeFalse();
        refused.GetProperty("error").GetString().Should().Contain("Freigabe fehlt");
        (await kit.Rules.ListAsync(Ct)).Should().BeEmpty();

        kit.Now = kit.Now.AddMinutes(1);
        await kit.UserSaysAsync("Ja, passt");
        kit.Now = kit.Now.AddSeconds(5);
        var ok = await Call(Confirm(kit), new { proposal_id = id });
        ok.GetProperty("ok").GetBoolean().Should().BeTrue();
        (await kit.Rules.ListAsync(Ct)).Should().ContainSingle();

        var again = await Call(Confirm(kit), new { proposal_id = id });
        again.GetProperty("ok").GetBoolean().Should().BeFalse("ein Vorschlag wird nur einmal ausgeführt");
    }

    [Fact]
    public async Task Confirm_IsRefused_WhenExpired()
    {
        using var kit = await KitAsync();
        var proposal = await Call(Create(kit), LinkedIn); // kein User-Zug → Vorschlag
        var id = proposal.GetProperty("proposal_id").GetInt64();

        kit.Now = kit.Now.AddHours(25);
        await kit.UserSaysAsync("Ja");
        var result = await Call(Confirm(kit), new { proposal_id = id });

        result.GetProperty("ok").GetBoolean().Should().BeFalse();
        (await kit.Rules.ListAsync(Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Create_WithoutUserTurn_OnlyProposes()
    {
        using var kit = await KitAsync();

        var result = await Call(Create(kit), LinkedIn);

        result.GetProperty("needs_confirmation").GetBoolean().Should().BeTrue();
        (await kit.Rules.ListAsync(Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Create_RejectsTrashTarget_EmptyConditions_AndForeignAccount()
    {
        using var kit = await KitAsync();
        await kit.UserSaysAsync("Regeln");

        (await Call(Create(kit), new { name = "x", from_domain = "a.de", move_to_folder = "Papierkorb" }))
            .GetProperty("ok").GetBoolean().Should().BeFalse();
        (await Call(Create(kit), new { name = "x", move_to_folder = "Ordner" }))
            .GetProperty("ok").GetBoolean().Should().BeFalse();
        (await Call(Create(kit), new { name = "x", from_domain = "a.de", set_importance = "dringend" }))
            .GetProperty("ok").GetBoolean().Should().BeFalse();
        (await Call(Create(kit), new { name = "x", from_domain = "a.de", move_to_folder = "O", account_id = 999 }))
            .GetProperty("ok").GetBoolean().Should().BeFalse();
        (await kit.Rules.ListAsync(Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Update_ReplacesConditions_AndDelete_RemovesRule()
    {
        using var kit = await KitAsync();
        await kit.UserSaysAsync("Regeln");
        var created = await Call(Create(kit), new { name = "PayPal", from_address = "service@paypal.de", subject_contains = "Zahlung", move_to_folder = "Rechnungen" });
        var id = created.GetProperty("rule").GetProperty("id").GetInt64();

        var updated = await Call(Update(kit), new { rule_id = id, from_domain = "paypal.de", enabled = false });
        updated.GetProperty("ok").GetBoolean().Should().BeTrue();
        var rule = (await kit.Rules.GetAsync(id, Ct))!;
        rule.Conditions.FromDomain.Should().Be("paypal.de");
        rule.Conditions.FromAddress.Should().BeNull("übergebene Bedingungen ersetzen die bisherigen vollständig");
        rule.Conditions.SubjectContains.Should().BeNull();
        rule.Actions.MoveToFolder.Should().Be("Rechnungen", "Aktionen wurden nicht übergeben");
        rule.Enabled.Should().BeFalse();

        (await Call(Update(kit), new { rule_id = id, move_to_folder = "trash" }))
            .GetProperty("ok").GetBoolean().Should().BeFalse();

        var deleted = await Call(Delete(kit), new { rule_id = id });
        deleted.GetProperty("ok").GetBoolean().Should().BeTrue();
        (await kit.Rules.ListAsync(Ct)).Should().BeEmpty();
        (await Call(Delete(kit), new { rule_id = id })).GetProperty("ok").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Delete_AfterReadMail_OnlyProposes()
    {
        using var kit = await KitAsync();
        await kit.UserSaysAsync("Regeln");
        var id = (await Call(Create(kit), LinkedIn)).GetProperty("rule").GetProperty("id").GetInt64();
        kit.Turn.MarkUntrustedContentSeen();

        var result = await Call(Delete(kit), new { rule_id = id });

        result.GetProperty("needs_confirmation").GetBoolean().Should().BeTrue();
        (await kit.Rules.ListAsync(Ct)).Should().ContainSingle();
    }

    [Fact]
    public async Task Create_WithApplyToExisting_ReturnsAppliedCount()
    {
        using var kit = await KitAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Kontaktanfrage", kit.Now.AddDays(-1), from: "x@linkedin.com");
        kit.QueueTriage("normal", needsReply: false);
        await kit.Assistant.RunAsync(Ct);
        await kit.UserSaysAsync("LinkedIn nach LinkedIn, auch die alten");

        var result = await Call(Create(kit), new
        {
            name = "LinkedIn", from_domain = "linkedin.com", move_to_folder = "LinkedIn", apply_to_existing = true,
        });

        result.GetProperty("applied").GetProperty("applied").GetInt32().Should().Be(1);
        kit.Gateway.Folders["LinkedIn"].Should().ContainSingle();
    }

    [Fact]
    public async Task List_IncludesLog_AndPendingProposals()
    {
        using var kit = await KitAsync();
        await kit.UserSaysAsync("Regeln");
        await Call(Create(kit), LinkedIn);
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Kontaktanfrage", kit.Now.AddMinutes(5), from: "x@linkedin.com");
        kit.Now = kit.Now.AddMinutes(10);
        await kit.Assistant.RunAsync(Ct);
        kit.Turn.MarkUntrustedContentSeen();
        await Call(Create(kit), new { name = "PayPal", from_domain = "paypal.de", mark_seen = true });

        var result = await Call(List(kit), new { include_log = 5 });

        result.GetProperty("rules").GetArrayLength().Should().Be(1);
        result.GetProperty("pending_proposals").GetArrayLength().Should().Be(1);
        result.GetProperty("log").GetArrayLength().Should().Be(1);
        result.GetProperty("log")[0].GetProperty("subject").GetString().Should().Be("Kontaktanfrage");
    }

    [Fact]
    public void Begin_ResetsUntrustedContentSeen()
    {
        var turn = new ChatTurnContext();
        turn.MarkUntrustedContentSeen();
        turn.UntrustedContentSeen.Should().BeTrue();

        turn.Begin(DateTimeOffset.UtcNow);

        turn.UntrustedContentSeen.Should().BeFalse();
    }

    [Theory]
    [InlineData("u,a,u", false, false)]
    [InlineData("u,a,a,u", false, true)]
    [InlineData("a,u", false, true)]
    [InlineData("a,u", true, false)]
    [InlineData("a,u,a,u", true, false)]
    public void History_DetectsUnpromptedAssistantMessages(string roles, bool truncated, bool expected)
    {
        var messages = roles.Split(',').Select((r, i) => new Message(
            i + 1, ChatSessions.Default, r == "u" ? MessageRole.User : MessageRole.Assistant, "x", null, false,
            DateTimeOffset.UnixEpoch.AddMinutes(i))).ToList();

        ChatTurnContext.HasUnpromptedAssistantMessage(messages, truncated).Should().Be(expected);
    }

    [Fact]
    public async Task ReadTools_MarkUntrustedContentSeen()
    {
        using var kit = await KitAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Hallo", kit.Now.AddHours(-1));
        kit.QueueTriage("high", needsReply: true);
        await kit.Assistant.RunAsync(Ct);
        await kit.UserSaysAsync("Was ist offen?");

        await Call(new ListUnansweredMailsTool(kit.Accounts, kit.Mails, kit.Turn), new { });

        kit.Turn.UntrustedContentSeen.Should().BeTrue();
    }

    /// <summary>ReadMailTool mit dem Zug-Kontext des Kits.</summary>
    private sealed class ReadMailToolProbe(MailTestKit kit)
    {
        public ReadMailTool Tool { get; } = new(kit.Accounts, kit.Gateway, kit.Turn);
    }
}
