using System.Text.Json;
using AwesomeAssertions;
using MimeKit;
using NauAssist.Backend.Features.Mail;
using NauAssist.Backend.Features.Mail.Client;
using NauAssist.Backend.Features.Mail.Rules;
using NauAssist.Backend.Features.Mail.Rules.Tools;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Mail.Rules;

/// <summary>Weiterleiten nur nach Bestätigung durch den Nutzer — nie durch das Sprachmodell.</summary>
public sealed class MailRuleForwardTests
{
    private const string Target = "steuer@kanzlei.example";
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static async Task<MailTestKit> KitAsync()
    {
        var kit = new MailTestKit();
        var now = kit.Now;
        kit.Now = now.AddDays(-30);
        await kit.AddAccountAsync();
        kit.Now = now;
        return kit;
    }

    private static Task<MailRule> RuleAsync(MailTestKit kit, string? folder = null) => kit.Rules.CreateAsync(
        "Rechnungen", null, null, new(null, "shop.example", null, null), new(folder, false, null, Target), kit.Now, Ct);

    private static async Task<MailRule> ConfirmedAsync(MailTestKit kit, string? folder = null)
    {
        var rule = await RuleAsync(kit, folder);
        return (await kit.Rules.ConfirmForwardAsync(rule.Id, Target, rule.UpdatedAt, kit.Now, Ct))!;
    }

    private static void Arrive(MailTestKit kit, uint uid, string from = "rechnung@shop.example")
    {
        kit.Gateway.Add(FakeMailGateway.InboxName, uid, $"Rechnung {uid}", kit.Now.AddMinutes(1), from: from, automated: true);
        kit.Now = kit.Now.AddMinutes(5);
    }

    [Fact]
    public async Task Unconfirmed_ForwardsNothing()
    {
        using var kit = await KitAsync();
        var rule = await RuleAsync(kit);
        rule.ForwardPending.Should().BeTrue();
        Arrive(kit, 1);

        await kit.Assistant.RunAsync(Ct);

        kit.Sender.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Confirmed_ForwardsOnce_WithMarkerAndAttachments()
    {
        using var kit = await KitAsync();
        await ConfirmedAsync(kit, folder: "Rechnungen");
        Arrive(kit, 1);
        var body = new BodyBuilder { TextBody = "Anbei die Rechnung." };
        body.Attachments.Add("rechnung.pdf", [1, 2, 3]);
        kit.Gateway.Raw[1] = new MimeMessage
        {
            Subject = "Rechnung 1", MessageId = "msg-1@example.org", Body = body.ToMessageBody(),
        };

        await kit.Assistant.RunAsync(Ct);
        await kit.Assistant.RunAsync(Ct);

        var sent = kit.Sender.Sent.Should().ContainSingle().Subject.Message;
        sent.To.Mailboxes.Single().Address.Should().Be(Target);
        sent.Subject.Should().Be("WG: Rechnung 1");
        sent.Headers.Contains(MailComposer.ForwardedHeader).Should().BeTrue();
        sent.TextBody.Should().Contain("Anbei die Rechnung.");
        sent.Attachments.Should().ContainSingle();
        kit.Gateway.Folders["Rechnungen"].Should().ContainSingle("die übrigen Aktionen laufen weiter");
    }

    [Fact]
    public async Task FailedMoveAfterForward_DoesNotForwardAgain()
    {
        using var kit = await KitAsync();
        await ConfirmedAsync(kit, folder: "Rechnungen");
        Arrive(kit, 1);
        kit.Gateway.FailMove = true;

        await kit.Assistant.RunAsync(Ct);
        kit.Gateway.FailMove = false;
        await kit.Assistant.RunAsync(Ct);

        kit.Sender.Sent.Should().ContainSingle();
        kit.Gateway.Folders["Rechnungen"].Should().ContainSingle();
    }

    [Fact]
    public async Task ApplyToExisting_NeverForwards()
    {
        using var kit = await KitAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Alt", kit.Now.AddDays(-1), from: "a@shop.example", automated: true);
        await kit.Assistant.RunAsync(Ct);
        var rule = await ConfirmedAsync(kit, folder: "Rechnungen");

        await kit.RuleEngine.ApplyToExistingAsync(rule.Id, kit.Now, Ct);

        kit.Sender.Sent.Should().BeEmpty();
        kit.Gateway.Folders["Rechnungen"].Should().ContainSingle();
    }

    [Theory]
    [InlineData(true, "rechnung@shop.example")]
    [InlineData(false, "x@shop.example")]
    public async Task Loops_AreNotForwarded(bool marked, string from)
    {
        using var kit = await KitAsync();
        var rule = await kit.Rules.CreateAsync("R", null, null, new(null, "shop.example", null, null),
            new(null, false, null, "x@shop.example"), kit.Now, Ct);
        await kit.Rules.ConfirmForwardAsync(rule.Id, "x@shop.example", rule.UpdatedAt, kit.Now, Ct);
        Arrive(kit, 1, from);
        if (marked)
        {
            kit.Gateway.Raw[1] = new MimeMessage { MessageId = "msg-1@example.org", Body = new TextPart("plain") };
            kit.Gateway.Raw[1].Headers.Add(MailComposer.ForwardedHeader, "1");
        }

        await kit.Assistant.RunAsync(Ct);

        kit.Sender.Sent.Should().BeEmpty();
        (await kit.Rules.ListLogAsync(10, Ct)).Should().Contain(l => l.Actions.Contains("Schleife"));
    }

    [Fact]
    public async Task ChangedAddressConditionsOrAccount_NeedNewConfirmation_NameDoesNot()
    {
        using var kit = await KitAsync();
        var account = await kit.AddAccountAsync("Zweites");

        async Task<bool> StillConfirmed(MailRulePatch patch)
        {
            var rule = await ConfirmedAsync(kit);
            return (await kit.Rules.UpdateAsync(rule.Id, patch, kit.Now, Ct, MailRuleEditor.User))!.ForwardConfirmedAt is not null;
        }

        (await StillConfirmed(new("Neuer Name", null, false, null, null, null, null))).Should().BeTrue();
        (await StillConfirmed(new(null, null, false, null, null, null, new("Ordner", false, null, Target)))).Should().BeTrue();
        (await StillConfirmed(new(null, null, false, null, null, null, new(null, false, null, "neu@x.example")))).Should().BeFalse();
        (await StillConfirmed(new(null, null, false, null, null, new(null, "example", null, null), null))).Should().BeFalse();
        (await StillConfirmed(new(null, account.Id, false, null, null, null, null))).Should().BeFalse();
    }

    [Fact]
    public async Task Confirm_RejectsWrongAddressOrOutdatedVersion()
    {
        using var kit = await KitAsync();
        var rule = await RuleAsync(kit);

        (await kit.Rules.ConfirmForwardAsync(rule.Id, "anders@x.example", rule.UpdatedAt, kit.Now, Ct)).Should().BeNull();
        (await kit.Rules.ConfirmForwardAsync(rule.Id, Target, rule.UpdatedAt.AddMinutes(-1), kit.Now, Ct)).Should().BeNull();
        (await kit.Rules.GetAsync(rule.Id, Ct))!.ForwardConfirmedAt.Should().BeNull();
    }

    [Fact]
    public async Task AgentTools_CannotActivateForwarding()
    {
        using var kit = await KitAsync();
        await kit.UserSaysAsync($"Leite Rechnungen an {Target} weiter");
        var create = new CreateMailRuleTool(kit.Accounts, kit.Rules, kit.RuleEngine, kit.Turn, kit.Clock);

        var result = await create.ExecuteAsync(JsonSerializer.SerializeToElement(
            new { name = "R", from_domain = "shop.example", forward_to = Target }), Ct);

        result.GetProperty("rule").GetProperty("actions").GetProperty("forward_confirmed_by_user").GetBoolean().Should().BeFalse();
        result.GetProperty("note").GetString().Should().Contain("bestätigen");
        (await kit.Rules.ListAsync(Ct)).Single().ForwardPending.Should().BeTrue();
    }

    [Fact]
    public async Task AgentTools_ChangingOrReenabling_DropsConfirmation_AndKeepsAddress()
    {
        using var kit = await KitAsync();
        var rule = await ConfirmedAsync(kit);
        await kit.UserSaysAsync("Ändere die Regel");
        var update = new UpdateMailRuleTool(kit.Accounts, kit.Rules, kit.RuleEngine, kit.Turn, kit.Clock);

        // Andere Aktion: Weiterleitung bleibt unverändert bestätigt.
        await update.ExecuteAsync(JsonSerializer.SerializeToElement(new { rule_id = rule.Id, mark_seen = true }), Ct);
        var kept = (await kit.Rules.GetAsync(rule.Id, Ct))!;
        kept.Actions.ForwardTo.Should().Be(Target);
        kept.ForwardConfirmedAt.Should().NotBeNull();

        await update.ExecuteAsync(JsonSerializer.SerializeToElement(new { rule_id = rule.Id, enabled = false }), Ct);
        await update.ExecuteAsync(JsonSerializer.SerializeToElement(new { rule_id = rule.Id, enabled = true }), Ct);
        (await kit.Rules.GetAsync(rule.Id, Ct))!.ForwardConfirmedAt.Should().BeNull();
    }

    [Theory]
    [InlineData("a@b.example, c@d.example")]
    [InlineData("keine-adresse")]
    [InlineData("a@b.example\r\nBcc: x@y.example")]
    public void Validate_RejectsBadForwardAddress(string address) =>
        MailRuleMatcher.Validate(new("x@y.example", null, null, null), new(null, false, null, address)).Ok.Should().BeFalse();
}
