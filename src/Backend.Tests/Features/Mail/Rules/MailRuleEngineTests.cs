using AwesomeAssertions;
using NauAssist.Backend.Features.Mail;
using NauAssist.Backend.Features.Mail.Rules;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Mail.Rules;

public sealed class MailRuleEngineTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    /// <summary>Konto vor 30 Tagen angelegt, Regel jetzt — Mails danach gelten als neu.</summary>
    private static async Task SetupAccountAsync(MailTestKit kit)
    {
        var now = kit.Now;
        kit.Now = now.AddDays(-30);
        await kit.AddAccountAsync();
        kit.Now = now;
    }

    private static Task<MailRule> RuleAsync(
        MailTestKit kit, string domain, string? folder, int? priority = null,
        bool markSeen = false, MailImportance? importance = null) =>
        kit.Rules.CreateAsync($"Regel {domain}", null, priority, new(null, domain, null, null),
            new(folder, markSeen, importance), kit.Now, Ct);

    [Fact]
    public async Task Rule_MovesMatchingMail_BeforeTriage_WithoutLlm()
    {
        using var kit = new MailTestKit();
        await SetupAccountAsync(kit);
        await RuleAsync(kit, "linkedin.com", "LinkedIn");
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Neue Kontaktanfrage", kit.Now.AddMinutes(5), from: "x@e.linkedin.com");
        kit.Now = kit.Now.AddMinutes(10);

        var result = await kit.Assistant.RunAsync(Ct);

        result.RulesApplied.Should().Be(1);
        result.Errors.Should().Be(0);
        kit.Gateway.Folders["LinkedIn"].Should().ContainSingle().Which.Subject.Should().Be("Neue Kontaktanfrage");
        kit.Gateway.Folders[FakeMailGateway.InboxName].Should().BeEmpty();
        kit.Llm.CapturedCalls.Should().BeEmpty("die verschobene Mail wird nicht mehr eingestuft");
        var log = await kit.Rules.ListLogAsync(10, Ct);
        log.Should().ContainSingle().Which.TargetFolder.Should().Be("LinkedIn");
        log[0].Actions.Should().Contain("LinkedIn");
    }

    [Fact]
    public async Task Rule_PriorityDecidesTarget()
    {
        using var kit = new MailTestKit();
        await SetupAccountAsync(kit);
        await RuleAsync(kit, "example.org", "Spaeter", priority: 20);
        await RuleAsync(kit, "example.org", "Zuerst", priority: 5);
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Hallo", kit.Now.AddMinutes(5));
        kit.Now = kit.Now.AddMinutes(10);

        await kit.Assistant.RunAsync(Ct);

        kit.Gateway.Folders.Should().ContainKey("Zuerst").And.NotContainKey("Spaeter");
    }

    [Fact]
    public async Task NewRule_DoesNotTouchOlderMirroredMails()
    {
        using var kit = new MailTestKit();
        await SetupAccountAsync(kit);
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Alt", kit.Now.AddHours(-3));
        kit.QueueTriage("normal", needsReply: false);
        await kit.Assistant.RunAsync(Ct);

        await RuleAsync(kit, "example.org", "Ordner");
        kit.Now = kit.Now.AddMinutes(20);
        var result = await kit.Assistant.RunAsync(Ct);

        result.RulesApplied.Should().Be(0);
        kit.Gateway.Folders[FakeMailGateway.InboxName].Should().ContainSingle();
    }

    [Fact]
    public async Task Rule_DoesNotReapply_AfterUserMovedMailBack()
    {
        using var kit = new MailTestKit();
        await SetupAccountAsync(kit);
        await RuleAsync(kit, "example.org", "Ordner");
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Hallo", kit.Now.AddMinutes(5), messageId: "hallo@example.org");
        kit.Now = kit.Now.AddMinutes(10);
        await kit.Assistant.RunAsync(Ct);
        kit.Gateway.Folders["Ordner"].Should().ContainSingle();

        // User holt sie zurück: neue UID, gleiche Message-ID.
        kit.Gateway.Folders["Ordner"].Clear();
        kit.Gateway.Add(FakeMailGateway.InboxName, 99, "Hallo", kit.Now.AddMinutes(-5), messageId: "hallo@example.org");
        kit.QueueTriage("normal", needsReply: false);
        kit.Now = kit.Now.AddMinutes(20);
        var result = await kit.Assistant.RunAsync(Ct);

        result.RulesApplied.Should().Be(0);
        kit.Gateway.Folders[FakeMailGateway.InboxName].Should().ContainSingle();
    }

    [Fact]
    public async Task Rule_IgnoresMailsOlderThanAccount()
    {
        using var kit = new MailTestKit();
        await RuleAsync(kit, "example.org", "Ordner");
        kit.Now = kit.Now.AddDays(2);
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Bestand", kit.Now.AddDays(-1));
        kit.QueueTriage("normal", needsReply: false);

        var result = await kit.Assistant.RunAsync(Ct);

        result.RulesApplied.Should().Be(0);
        kit.Gateway.Folders[FakeMailGateway.InboxName].Should().ContainSingle();
    }

    [Fact]
    public async Task Rule_GivesUpAfterThreeFailedAttempts()
    {
        using var kit = new MailTestKit();
        await SetupAccountAsync(kit);
        await RuleAsync(kit, "example.org", "Ordner");
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Hallo", kit.Now.AddMinutes(5));
        kit.Gateway.FailMove = true;

        for (var i = 0; i < 3; i++)
        {
            kit.Now = kit.Now.AddMinutes(20);
            kit.QueueTriage("normal", needsReply: false);
            (await kit.Assistant.RunAsync(Ct)).Errors.Should().Be(1);
        }

        kit.Now = kit.Now.AddMinutes(20);
        var last = await kit.Assistant.RunAsync(Ct);
        last.Errors.Should().Be(0);
        kit.Gateway.MoveCalls.Should().Be(3);
    }

    [Fact]
    public async Task RuleImportanceLow_SkipsLlm_AndNeedsNoReply()
    {
        using var kit = new MailTestKit();
        await SetupAccountAsync(kit);
        await RuleAsync(kit, "example.org", null, importance: MailImportance.Low, markSeen: true);
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Newsletter", kit.Now.AddMinutes(5));
        kit.Now = kit.Now.AddMinutes(10);

        var result = await kit.Assistant.RunAsync(Ct);

        result.RulesApplied.Should().Be(1);
        kit.Llm.CapturedCalls.Should().BeEmpty();
        kit.Gateway.SeenCalls.Should().ContainSingle();
        var row = (await kit.Mails.ListAllAsync(Ct)).Single();
        row.Importance.Should().Be(MailImportance.Low);
        row.NeedsReply.Should().BeFalse();
        row.TriageReason.Should().Be("Regel: Regel example.org");
    }

    [Fact]
    public async Task RuleImportanceHigh_OverridesLlm_KeepsNeedsReply()
    {
        using var kit = new MailTestKit();
        await SetupAccountAsync(kit);
        await RuleAsync(kit, "example.org", null, importance: MailImportance.High);
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Vom Chef", kit.Now.AddMinutes(5));
        kit.QueueTriage("low", needsReply: true);
        kit.Now = kit.Now.AddMinutes(10);

        await kit.Assistant.RunAsync(Ct);

        var row = (await kit.Mails.ListAllAsync(Ct)).Single();
        row.Importance.Should().Be(MailImportance.High);
        row.NeedsReply.Should().BeTrue();
    }

    [Fact]
    public async Task ApplyToExisting_MovesOlderInboxMails_AndReportsExamples()
    {
        using var kit = new MailTestKit();
        await SetupAccountAsync(kit);
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Alt 1", kit.Now.AddDays(-2));
        kit.Gateway.Add(FakeMailGateway.InboxName, 2, "Alt 2", kit.Now.AddDays(-1), from: "bob@other.org");
        kit.QueueTriage("normal", needsReply: false);
        kit.QueueTriage("normal", needsReply: false);
        await kit.Assistant.RunAsync(Ct);
        var rule = await RuleAsync(kit, "example.org", "Ordner");

        var result = await kit.RuleEngine.ApplyToExistingAsync(rule.Id, kit.Now, Ct);

        result.Applied.Should().Be(1);
        result.Examples.Should().Equal("Alt 1 → Ordner");
        kit.Gateway.Folders["Ordner"].Should().ContainSingle();
        kit.Gateway.Folders[FakeMailGateway.InboxName].Should().ContainSingle().Which.Subject.Should().Be("Alt 2");
    }

    [Fact]
    public async Task Rule_SortsSameMessageInSecondAccount()
    {
        using var kit = new MailTestKit();
        await SetupAccountAsync(kit);
        await RuleAsync(kit, "example.org", "Ordner");
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Newsletter", kit.Now.AddMinutes(5), messageId: "nl@example.org");
        kit.Now = kit.Now.AddMinutes(10);
        await kit.Assistant.RunAsync(Ct);

        // Zweites Postfach bekommt dieselbe Mail (gleiche Message-ID) erst im nächsten Takt.
        var now = kit.Now;
        kit.Now = now.AddDays(-30);
        await kit.AddAccountAsync("Zweites");
        kit.Now = now.AddMinutes(20);
        kit.Gateway.Folders["Ordner"].Clear();
        kit.Gateway.Add(FakeMailGateway.InboxName, 50, "Newsletter", now.AddMinutes(-4), messageId: "nl@example.org");
        kit.QueueTriage("normal", needsReply: false);

        var result = await kit.Assistant.RunAsync(Ct);

        result.RulesApplied.Should().Be(1, "das zweite Postfach hat seine Kopie noch nie sortiert");
        kit.Gateway.Folders["Ordner"].Should().ContainSingle();
    }

    [Fact]
    public async Task ApplyToExisting_IncludesMailsOlderThanAccount()
    {
        using var kit = new MailTestKit();
        await kit.AddAccountAsync();
        kit.Gateway.Add(FakeMailGateway.InboxName, 1, "Bestand", kit.Now.AddDays(-3));
        kit.QueueTriage("normal", needsReply: false);
        await kit.Assistant.RunAsync(Ct);
        var rule = await RuleAsync(kit, "example.org", "Ordner");

        var result = await kit.RuleEngine.ApplyToExistingAsync(rule.Id, kit.Now, Ct);

        result.Applied.Should().Be(1, "der User hat das Aufräumen des Bestands ausdrücklich verlangt");
    }
}
