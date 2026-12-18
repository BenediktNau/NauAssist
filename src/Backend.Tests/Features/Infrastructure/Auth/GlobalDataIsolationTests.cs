using AwesomeAssertions;
using NauAssist.Backend.Features.AutonomousAgent.Sources.WhatsApp;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Rules;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Infrastructure.Auth;

/// <summary>
/// Daten, die früher instanzweit geteilt waren (Rules, Persona, Pushover) und
/// WhatsApp-Sessions müssen pro User getrennt sein.
/// </summary>
public sealed class GlobalDataIsolationTests
{
    private static IUserContext User(string id)
    {
        var holder = new UserContextHolder();
        holder.Set(id);
        return holder;
    }

    [Fact]
    public async Task Rules_SindProUserGetrennt_AuchBeimLoeschen()
    {
        using var temp = new TempSqliteDb();
        var alice = new RuleRepository(temp.AppDb, User("alice"));
        var bob = new RuleRepository(temp.AppDb, User("bob"));

        var rule = await alice.AddAsync(
            new Rule(0, "Keine Termine vor 9", DayOfWeekFlags.WeekdaysOnly, null, null, RuleHardness.Hard,
                DateTimeOffset.Parse("2026-06-11T10:00:00Z")),
            CancellationToken.None);

        (await bob.ListAllAsync(CancellationToken.None)).Should().BeEmpty();
        (await bob.DeleteAsync(rule.Id, CancellationToken.None)).Should().BeFalse();
        (await alice.ListAllAsync(CancellationToken.None)).Should().ContainSingle();
    }

    [Fact]
    public async Task Persona_IstProUserGetrennt()
    {
        using var temp = new TempSqliteDb();
        var alice = new AppSettingsRepository(temp.AppDb, User("alice"));
        var bob = new AppSettingsRepository(temp.AppDb, User("bob"));

        await alice.SetUserPersonaAsync("spielt Volleyball", CancellationToken.None);

        (await alice.GetUserPersonaAsync(CancellationToken.None)).Should().Be("spielt Volleyball");
        (await bob.GetUserPersonaAsync(CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task Pushover_IstProUserGetrennt()
    {
        using var temp = new TempSqliteDb();
        var alice = new AppSettingsRepository(temp.AppDb, User("alice"));
        var bob = new AppSettingsRepository(temp.AppDb, User("bob"));

        await alice.SetPushoverAsync(new PushoverSettings("token-a", "user-a"), CancellationToken.None);

        (await bob.GetPushoverAsync(CancellationToken.None)).IsConfigured.Should().BeFalse();
        (await alice.GetPushoverAsync(CancellationToken.None)).Token.Should().Be("token-a");
    }

    [Fact]
    public async Task WhatsAppSession_GehoertNurDemErstenUser()
    {
        using var temp = new TempSqliteDb();
        var alice = new WhatsAppSessionRepository(temp.AppDb, User("alice"));
        var bob = new WhatsAppSessionRepository(temp.AppDb, User("bob"));
        var now = DateTimeOffset.Parse("2026-06-11T10:00:00Z");

        (await alice.ClaimAsync("sess-1", now, CancellationToken.None)).Should().BeTrue();
        (await bob.ClaimAsync("sess-1", now, CancellationToken.None)).Should().BeFalse();

        (await alice.IsOwnedAsync("sess-1", CancellationToken.None)).Should().BeTrue();
        (await bob.IsOwnedAsync("sess-1", CancellationToken.None)).Should().BeFalse();

        await bob.ReleaseAsync("sess-1", CancellationToken.None); // fremde Session: kein Effekt
        (await alice.IsOwnedAsync("sess-1", CancellationToken.None)).Should().BeTrue();

        await alice.ReleaseAsync("sess-1", CancellationToken.None);
        (await alice.IsOwnedAsync("sess-1", CancellationToken.None)).Should().BeFalse();
    }

    [Theory]
    [InlineData("3f2b8c1e-9d4a-4b7c-8e21-5a6f7d8c9b0a", true)]
    [InlineData("sess_1-A", true)]
    [InlineData("..", false)]
    [InlineData("../../etc", false)]
    [InlineData("a/b", false)]
    [InlineData("a\\b", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void WhatsAppSessionId_ErlaubtKeinPathTraversal(string? id, bool expected)
    {
        WhatsAppSessionRepository.IsValidId(id).Should().Be(expected);
    }
}
