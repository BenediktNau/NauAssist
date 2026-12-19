using AwesomeAssertions;
using NauAssist.Backend.Features.Mail;
using NauAssist.Backend.Features.Mail.Rules;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Mail.Rules;

public sealed class MailRuleRepositoryTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static readonly MailRuleConditions LinkedIn = new(null, "linkedin.com", null, null);
    private static readonly MailRuleActions ToLinkedIn = new("LinkedIn", false, null);

    private static MailRuleRepository Repo(MailTestKit kit) => new(kit.Db.AppDb, kit.User);

    [Fact]
    public async Task Create_List_Update_Delete_Roundtrip()
    {
        using var kit = new MailTestKit();
        var repo = Repo(kit);

        var a = await repo.CreateAsync("LinkedIn", null, null, LinkedIn, ToLinkedIn, kit.Now, Ct);
        var b = await repo.CreateAsync("PayPal", 3, null, new(null, "paypal.de", null, null),
            new("Rechnungen", true, MailImportance.Low), kit.Now, Ct);
        b.Priority.Should().BeGreaterThan(a.Priority, "ohne Priorität kommt eine Regel ans Ende");
        b.Actions.SetImportance.Should().Be(MailImportance.Low);
        b.AccountId.Should().Be(3);

        var list = await repo.ListAsync(Ct);
        list.Select(r => r.Name).Should().Equal("LinkedIn", "PayPal");

        kit.Now = kit.Now.AddHours(1);
        var disabled = await repo.UpdateAsync(a.Id, new MailRulePatch(null, null, false, null, false, null, null), kit.Now, Ct);
        disabled!.Enabled.Should().BeFalse();
        disabled.EffectiveFrom.Should().Be(a.EffectiveFrom, "nur Enabled geändert");

        kit.Now = kit.Now.AddHours(1);
        var changed = await repo.UpdateAsync(a.Id,
            new MailRulePatch("LI", null, false, 1, null, new(null, "linkedin.de", null, null), null), kit.Now, Ct);
        changed!.EffectiveFrom.Should().Be(kit.Now);
        changed.Name.Should().Be("LI");
        changed.Priority.Should().Be(1);
        changed.Conditions.FromDomain.Should().Be("linkedin.de");

        var cleared = await repo.UpdateAsync(b.Id, new MailRulePatch(null, null, true, null, null, null, null), kit.Now, Ct);
        cleared!.AccountId.Should().BeNull();

        (await repo.DeleteAsync(a.Id, Ct)).Should().BeTrue();
        (await repo.GetAsync(a.Id, Ct)).Should().BeNull();
    }

    [Fact]
    public async Task Rules_AreIsolatedPerUser()
    {
        using var kit = new MailTestKit();
        var repo = Repo(kit);
        var rule = await repo.CreateAsync("LinkedIn", null, null, LinkedIn, ToLinkedIn, kit.Now, Ct);

        kit.User.Set("anderer-user");
        (await repo.ListAsync(Ct)).Should().BeEmpty();
        (await repo.GetAsync(rule.Id, Ct)).Should().BeNull();
        (await repo.UpdateAsync(rule.Id, new MailRulePatch("x", null, false, null, null, null, null), kit.Now, Ct))
            .Should().BeNull();
        (await repo.DeleteAsync(rule.Id, Ct)).Should().BeFalse();
    }

    [Fact]
    public async Task NewMirrorRows_AreUnchecked_AndRecordFailure_MarksCheckedAfterThree()
    {
        using var kit = new MailTestKit();
        var repo = Repo(kit);
        var account = await kit.AddAccountAsync();
        var mail = kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Hallo", kit.Now);
        await kit.Mails.SyncAsync(account.Id, MailDirection.In, [mail], kit.Now, Ct);

        var unchecked1 = await repo.ListUncheckedInboxAsync(100, Ct);
        unchecked1.Should().ContainSingle();
        var id = unchecked1[0].Id;

        (await repo.RecordFailureAsync(id, kit.Now, Ct)).Should().Be(1);
        (await repo.RecordFailureAsync(id, kit.Now, Ct)).Should().Be(2);
        (await repo.ListUncheckedInboxAsync(100, Ct)).Should().ContainSingle();
        (await repo.RecordFailureAsync(id, kit.Now, Ct)).Should().Be(3);
        (await repo.ListUncheckedInboxAsync(100, Ct)).Should().BeEmpty();
        (await repo.ListInboxAsync(Ct)).Should().ContainSingle();
    }

    [Fact]
    public async Task MarkChecked_RemovesFromUnchecked()
    {
        using var kit = new MailTestKit();
        var repo = Repo(kit);
        var account = await kit.AddAccountAsync();
        var mail = kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Hallo", kit.Now);
        await kit.Mails.SyncAsync(account.Id, MailDirection.In, [mail], kit.Now, Ct);
        var id = (await repo.ListUncheckedInboxAsync(100, Ct))[0].Id;

        await repo.MarkCheckedAsync(id, kit.Now, Ct);

        (await repo.ListUncheckedInboxAsync(100, Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task HandledKeys_FindsLoggedRuleAndKey_AndLogListsNewestFirst()
    {
        using var kit = new MailTestKit();
        var repo = Repo(kit);
        await repo.AddLogAsync(new MailRuleLogEntry(7, "LinkedIn", 1, "k1", "k1", "Alt", "a@linkedin.com",
            "verschoben nach LinkedIn", "INBOX", "LinkedIn", kit.Now), Ct);
        await repo.AddLogAsync(new MailRuleLogEntry(8, "PayPal", 1, "k2", null, "Neu", "s@paypal.de",
            "gelesen", "INBOX", null, kit.Now.AddMinutes(1)), Ct);

        var handled = await repo.HandledKeysAsync(["k1", "k2", "k3"], Ct);
        handled.Should().BeEquivalentTo(new[] { (7L, 1L, "k1"), (8L, 1L, "k2") });

        var log = await repo.ListLogAsync(10, Ct);
        log.Select(l => l.Subject).Should().Equal("Neu", "Alt");

        kit.User.Set("anderer-user");
        (await repo.HandledKeysAsync(["k1"], Ct)).Should().BeEmpty();
        (await repo.ListLogAsync(10, Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task SetTriage_KeepsRuleImportance()
    {
        using var kit = new MailTestKit();
        var repo = Repo(kit);
        var account = await kit.AddAccountAsync();
        var mail = kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Chef", kit.Now);
        await kit.Mails.SyncAsync(account.Id, MailDirection.In, [mail], kit.Now, Ct);
        var id = (await repo.ListUncheckedInboxAsync(100, Ct))[0].Id;

        await repo.SetRuleImportanceAsync(id, MailImportance.High, Ct);
        await kit.Mails.SetTriageAsync(id, MailImportance.Low, needsReply: true, "LLM", kit.Now, Ct);

        var row = (await kit.Mails.ListAllAsync(Ct)).Single();
        row.Importance.Should().Be(MailImportance.High);
        row.NeedsReply.Should().BeTrue();
    }

    [Fact]
    public async Task Proposals_Roundtrip()
    {
        using var kit = new MailTestKit();
        var repo = Repo(kit);
        var p = await repo.AddProposalAsync("create", null, """{"name":"x"}""", kit.Now, Ct);

        (await repo.GetPendingProposalAsync(p.Id, Ct))!.PayloadJson.Should().Be("""{"name":"x"}""");
        (await repo.ListPendingProposalsAsync(kit.Now.AddHours(-1), Ct)).Should().ContainSingle();
        (await repo.ListPendingProposalsAsync(kit.Now.AddHours(1), Ct)).Should().BeEmpty();

        await repo.MarkProposalExecutedAsync(p.Id, kit.Now, Ct);
        (await repo.GetPendingProposalAsync(p.Id, Ct)).Should().BeNull();

        var other = await repo.AddProposalAsync("delete", 5, "{}", kit.Now, Ct);
        kit.User.Set("anderer-user");
        (await repo.GetPendingProposalAsync(other.Id, Ct)).Should().BeNull();
    }
}
