using AwesomeAssertions;
using NauAssist.Backend.Features.Mail;
using NauAssist.Backend.Features.Mail.Rules;

namespace NauAssist.Backend.Tests.Features.Mail.Rules;

public sealed class MailRuleMatcherTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-01T10:00:00Z");
    private static readonly DateTimeOffset AccountCreated = T0.AddDays(-30);

    private static MailMessage Mail(
        string from = "anna@example.org",
        string subject = "Hallo",
        string to = "me@example.org",
        long accountId = 1,
        DateTimeOffset? receivedAt = null,
        string? messageId = "m1@example.org") => new(
        1, accountId, "INBOX", 1, 1, MailDirection.In, messageId, null, [], from, "Anna", to, subject, "",
        receivedAt ?? T0.AddHours(1), false, false, false, null, null, false, null, null, null, null);

    private static MailRule Rule(
        long id,
        MailRuleConditions? c = null,
        MailRuleActions? a = null,
        int priority = 10,
        bool enabled = true,
        long? accountId = null,
        DateTimeOffset? effectiveFrom = null) => new(
        id, $"R{id}", accountId, priority, enabled,
        c ?? new MailRuleConditions(null, "example.org", null, null),
        a ?? new MailRuleActions("Ordner", false, null),
        effectiveFrom ?? T0, T0, T0);

    [Fact]
    public void FromDomain_MatchesSubdomain_CaseInsensitive()
    {
        var c = new MailRuleConditions(null, "linkedin.com", null, null);
        MailRuleMatcher.Matches(c, Mail(from: "X@E.LinkedIn.com")).Should().BeTrue();
        MailRuleMatcher.Matches(c, Mail(from: "x@linkedin.com")).Should().BeTrue();
        MailRuleMatcher.Matches(c, Mail(from: "x@notlinkedin.com")).Should().BeFalse();
    }

    [Fact]
    public void FromAddress_IsExact()
    {
        var c = new MailRuleConditions("service@paypal.de", null, null, null);
        MailRuleMatcher.Matches(c, Mail(from: "Service@PayPal.de")).Should().BeTrue();
        MailRuleMatcher.Matches(c, Mail(from: "service@paypal.de.evil.org")).Should().BeFalse();
    }

    [Fact]
    public void Conditions_AreAnded()
    {
        var c = new MailRuleConditions(null, "example.org", null, "Rechnung");
        MailRuleMatcher.Matches(c, Mail(subject: "Newsletter")).Should().BeFalse();
        MailRuleMatcher.Matches(c, Mail(subject: "Ihre RECHNUNG Nr. 4")).Should().BeTrue();
        MailRuleMatcher.Matches(new MailRuleConditions(null, null, "ME@", null), Mail()).Should().BeTrue();
    }

    [Fact]
    public void FirstMoveRuleByPriority_Wins_OtherActionsAccumulate()
    {
        var r1 = Rule(1, a: new MailRuleActions("A", false, null), priority: 1);
        var r2 = Rule(2, a: new MailRuleActions("B", true, null), priority: 2);

        var outcome = MailRuleMatcher.Evaluate([r2, r1], Mail(), AccountCreated);

        outcome.MoveRule.Should().Be(r1);
        outcome.MarkSeen.Should().BeTrue();
        outcome.Matched.Should().HaveCount(2);
        outcome.Matched[0].Should().Be(r1);
    }

    [Fact]
    public void Importance_FirstRuleWins()
    {
        var r1 = Rule(1, a: new MailRuleActions(null, false, MailImportance.Low), priority: 1);
        var r2 = Rule(2, a: new MailRuleActions(null, false, MailImportance.High), priority: 2);

        MailRuleMatcher.Evaluate([r1, r2], Mail(), AccountCreated).Importance.Should().Be(MailImportance.Low);
    }

    [Fact]
    public void IgnoresDisabled_OtherAccount_AndMailsBeforeCutoff()
    {
        MailRuleMatcher.Evaluate([Rule(1, enabled: false)], Mail(), AccountCreated).IsEmpty.Should().BeTrue();
        MailRuleMatcher.Evaluate([Rule(1, accountId: 2)], Mail(accountId: 1), AccountCreated).IsEmpty.Should().BeTrue();
        MailRuleMatcher.Evaluate([Rule(1, accountId: 1)], Mail(accountId: 1), AccountCreated).IsEmpty.Should().BeFalse();

        var old = Mail(receivedAt: T0.AddHours(-1));
        MailRuleMatcher.Evaluate([Rule(1)], old, AccountCreated).IsEmpty.Should().BeTrue();
        MailRuleMatcher.Evaluate([Rule(1)], old, AccountCreated, ignoreEffectiveFrom: true).IsEmpty.Should().BeFalse();

        var beforeAccount = Mail(receivedAt: T0.AddHours(1));
        MailRuleMatcher.Evaluate([Rule(1)], beforeAccount, T0.AddHours(2)).IsEmpty.Should().BeTrue();
        MailRuleMatcher.Evaluate([Rule(1)], beforeAccount, T0.AddHours(2), ignoreEffectiveFrom: true)
            .IsEmpty.Should().BeFalse("Aufräumen des Bestands ignoriert beide Stichtage");
    }

    [Fact]
    public void Validate_RejectsTrash_EmptyConditions_EmptyActions()
    {
        var c = new MailRuleConditions(null, "x.de", null, null);
        MailRuleMatcher.Validate(c, new MailRuleActions("Papierkorb", false, null)).Ok.Should().BeFalse();
        MailRuleMatcher.Validate(c, new MailRuleActions("trash", false, null)).Ok.Should().BeFalse();
        MailRuleMatcher.Validate(c, new MailRuleActions(null, false, null)).Ok.Should().BeFalse();
        MailRuleMatcher.Validate(new MailRuleConditions(null, " ", null, null), new MailRuleActions("A", false, null))
            .Ok.Should().BeFalse();
        MailRuleMatcher.Validate(c, new MailRuleActions("LinkedIn", false, null)).Ok.Should().BeTrue();
        foreach (var system in new[] { "inbox", "INBOX", "sent", "Gesendet", "Drafts", "Entwürfe" })
        {
            MailRuleMatcher.Validate(c, new MailRuleActions(system, false, null)).Ok.Should().BeFalse(system);
        }
        MailRuleMatcher.Validate(new MailRuleConditions(null, "*@", null, null), new MailRuleActions("A", false, null))
            .Ok.Should().BeFalse("eine leere Domain wäre keine Bedingung");
    }

    [Fact]
    public void NormalizeDomain_StripsWildcard()
    {
        MailRuleMatcher.NormalizeDomain("*@LinkedIn.com").Should().Be("linkedin.com");
        MailRuleMatcher.NormalizeDomain("@paypal.de ").Should().Be("paypal.de");
    }

    [Fact]
    public void MailKey_FallsBackWithoutMessageId()
    {
        MailRuleMatcher.MailKey(Mail()).Should().Be("m1@example.org");
        MailRuleMatcher.MailKey(Mail(from: "A@B.de", messageId: null))
            .Should().StartWith("a@b.de|Hallo|");
    }
}
