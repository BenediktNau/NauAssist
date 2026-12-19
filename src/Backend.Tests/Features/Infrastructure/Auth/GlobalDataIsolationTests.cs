using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Infrastructure.Llm;
using AwesomeAssertions;
using NauAssist.Backend.Features.AutonomousAgent.Sources.WhatsApp;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;
using NauAssist.Backend.Features.Rules;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Features.Settings.UpdateOllamaSettings;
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
        var alice = Repo(temp, "alice");
        var bob = Repo(temp, "bob");

        await alice.SetUserPersonaAsync("spielt Volleyball", CancellationToken.None);

        (await alice.GetUserPersonaAsync(CancellationToken.None)).Should().Be("spielt Volleyball");
        (await bob.GetUserPersonaAsync(CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task Pushover_IstProUserGetrennt()
    {
        using var temp = new TempSqliteDb();
        var alice = Repo(temp, "alice");
        var bob = Repo(temp, "bob");

        await alice.SetPushoverAsync(new PushoverSettings("token-a", "user-a"), CancellationToken.None);

        (await bob.GetPushoverAsync(CancellationToken.None)).IsConfigured.Should().BeFalse();
        (await alice.GetPushoverAsync(CancellationToken.None)).Token.Should().Be("token-a");
    }

    /// <summary>Setzt globale Vorgaben (app_settings), wie sie der Betreiber hinterlegt hat.</summary>
    private static async Task SetGlobalAsync(TempSqliteDb temp, params (string Key, string Value)[] values)
    {
        await using var db = temp.AppDb.CreateContext();
        foreach (var (key, value) in values)
        {
            var row = await db.AppSettings.FindAsync(key);
            if (row is null) db.AppSettings.Add(new AppSettingRow { Key = key, Value = value });
            else row.Value = value;
        }
        await db.SaveChangesAsync();
    }

    // --- Sprachmodell: echte Nutzer lesen nie globale Werte (keine Betreiber-Tokens für andere) ---

    /// <summary>Repository wie in Produktion: Auth an, das Heimnetz-Ollama ist vertrauenswürdig.</summary>
    private static AppSettingsRepository Repo(TempSqliteDb temp, string userId, bool authEnabled = true)
    {
        var user = new UserContextHolder();
        user.Set(userId);
        return new AppSettingsRepository(temp.AppDb, user, null,
            Options.Create(new AuthOptions { Enabled = authEnabled }),
            Options.Create(new NetworkOptions { TrustedHosts = ["ollama.lan"] }));
    }

    [Fact]
    public async Task RealUser_BestandTrustedHostOhneKey_NichtEingerichtet()
    {
        using var temp = await WithOperatorLlmAsync();
        await using (var db = temp.AppDb.CreateContext())
        {
            db.UserSettings.Add(new UserSettingRow { UserId = "alice", Key = "ollama.host", Value = "http://ollama.lan:11434" });
            db.UserSettings.Add(new UserSettingRow { UserId = "alice", Key = "llm.ollama.model", Value = "operator-model" });
            await db.SaveChangesAsync();
        }

        (await Repo(temp, "alice").IsLlmConfiguredAsync(CancellationToken.None))
            .Should().BeFalse("ein vertrauenswürdiger Host im Heimnetz braucht immer einen eigenen Key");
    }

    [Fact]
    public async Task DefaultUser_MitAuth_NutztKeineGlobalenWerte()
    {
        using var temp = await WithOperatorLlmAsync();
        var repo = Repo(temp, DefaultUser.Id);

        (await repo.IsLlmConfiguredAsync(CancellationToken.None)).Should().BeFalse();
        (await repo.GetOllamaAsync(CancellationToken.None)).ApiKey.Should().BeNull();
        (await repo.GetLlmAsync(CancellationToken.None)).OllamaModel.Should().BeEmpty();
    }

    [Fact]
    public async Task ProviderWechsel_LeertModell()
    {
        using var temp = await WithOperatorLlmAsync();
        var alice = Repo(temp, "alice");
        await alice.SetOllamaAsync(new OllamaUserSettings("http://alice-home:11434", null, 16384, 0.3), CancellationToken.None);
        await alice.SetLlmAsync(new LlmSettings("gemma4:26b", "mein Prompt"), CancellationToken.None);

        var r = await new UpdateOllamaSettingsHandler(alice).Handle(
            new UpdateOllamaSettingsRequest("", "sk-ant", 16384, 0.3, "anthropic"), CancellationToken.None);

        r.Ok.Should().BeTrue();
        var llm = await alice.GetLlmAsync(CancellationToken.None);
        llm.OllamaModel.Should().BeEmpty("ein Ollama-Modell passt nicht zu Claude");
        llm.SystemPrompt.Should().Be("mein Prompt");
        (await alice.IsLlmConfiguredAsync(CancellationToken.None)).Should().BeFalse();
    }

    private static async Task<TempSqliteDb> WithOperatorLlmAsync()
    {
        var temp = new TempSqliteDb();
        await SetGlobalAsync(temp,
            ("ollama.host", "http://ollama.lan:11434"), ("ollama.api_key", "operator-key"),
            ("llm.ollama.model", "operator-model"));
        return temp;
    }

    [Fact]
    public async Task RealUser_OhneEigeneWerte_NichtEingerichtet_UndKeineGlobalenWerte()
    {
        using var temp = await WithOperatorLlmAsync();
        var alice = Repo(temp, "alice");

        (await alice.IsLlmConfiguredAsync(CancellationToken.None)).Should().BeFalse();
        var o = await alice.GetOllamaAsync(CancellationToken.None);
        o.ApiKey.Should().BeNull();
        o.Host.Should().NotBe("http://ollama.lan:11434");
        (await alice.GetLlmAsync(CancellationToken.None)).OllamaModel.Should().NotBe("operator-model");
    }

    [Fact]
    public async Task RealUser_NurHostOhneModell_NichtEingerichtet()
    {
        using var temp = await WithOperatorLlmAsync();
        var alice = Repo(temp, "alice");
        await alice.SetOllamaAsync(new OllamaUserSettings("http://alice-home:11434", null, 16384, 0.3), CancellationToken.None);

        (await alice.IsLlmConfiguredAsync(CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task RealUser_BestandHostUndModell_GiltAlsOllama()
    {
        using var temp = await WithOperatorLlmAsync();
        await using (var db = temp.AppDb.CreateContext())
        {
            db.UserSettings.Add(new UserSettingRow { UserId = "alice", Key = "ollama.host", Value = "http://alice-home:11434" });
            db.UserSettings.Add(new UserSettingRow { UserId = "alice", Key = "llm.ollama.model", Value = "qwen3:8b" });
            await db.SaveChangesAsync();
        }
        var alice = Repo(temp, "alice");

        (await alice.IsLlmConfiguredAsync(CancellationToken.None)).Should().BeTrue();
        (await alice.GetOllamaAsync(CancellationToken.None)).Provider.Should().Be(LlmProvider.Ollama);
    }

    [Fact]
    public async Task RealUser_OpenAIOhneKey_NichtEingerichtet()
    {
        using var temp = await WithOperatorLlmAsync();
        var alice = Repo(temp, "alice");
        await alice.SetOllamaAsync(new OllamaUserSettings("", null, 16384, 0.3, LlmProvider.OpenAI), CancellationToken.None);
        await alice.SetLlmAsync(new LlmSettings("gpt-5"), CancellationToken.None);

        (await alice.IsLlmConfiguredAsync(CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task RealUser_OpenAIMitKey_Eingerichtet()
    {
        using var temp = await WithOperatorLlmAsync();
        var alice = Repo(temp, "alice");
        await alice.SetOllamaAsync(new OllamaUserSettings("", "sk-alice", 16384, 0.3, LlmProvider.OpenAI), CancellationToken.None);
        await alice.SetLlmAsync(new LlmSettings("gpt-5"), CancellationToken.None);

        (await alice.IsLlmConfiguredAsync(CancellationToken.None)).Should().BeTrue();
        var o = await alice.GetOllamaAsync(CancellationToken.None);
        o.Provider.Should().Be(LlmProvider.OpenAI);
        o.ApiKey.Should().Be("sk-alice");
    }

    [Fact]
    public async Task RealUser_GleicherHostWieBetreiber_BekommtKeinenBetreiberKey()
    {
        using var temp = await WithOperatorLlmAsync();
        var alice = Repo(temp, "alice");
        await alice.SetOllamaAsync(new OllamaUserSettings("http://ollama.lan:11434", null, 16384, 0.3), CancellationToken.None);

        (await alice.GetOllamaAsync(CancellationToken.None)).ApiKey.Should().BeNull();
    }

    [Fact]
    public async Task DefaultUser_NutztGlobaleWerte_UndGiltAlsEingerichtet()
    {
        using var temp = await WithOperatorLlmAsync();
        var single = new AppSettingsRepository(temp.AppDb, new UserContextHolder());

        (await single.IsLlmConfiguredAsync(CancellationToken.None)).Should().BeTrue();
        var o = await single.GetOllamaAsync(CancellationToken.None);
        o.Host.Should().Be("http://ollama.lan:11434");
        o.ApiKey.Should().Be("operator-key");
        (await single.GetLlmAsync(CancellationToken.None)).OllamaModel.Should().Be("operator-model");
    }

    [Fact]
    public async Task LlmSettings_SindProUserGetrennt()
    {
        using var temp = await WithOperatorLlmAsync();
        var alice = Repo(temp, "alice");
        var bob = Repo(temp, "bob");

        await alice.SetLlmAsync(new LlmSettings("gpt-5", null), CancellationToken.None);

        (await alice.GetLlmAsync(CancellationToken.None)).OllamaModel.Should().Be("gpt-5");
        (await bob.GetLlmAsync(CancellationToken.None)).OllamaModel.Should().BeEmpty();
    }

    [Fact]
    public async Task OllamaApiKey_EigenerKeyBleibtBeiNullErhalten()
    {
        using var temp = new TempSqliteDb();
        var alice = Repo(temp, "alice");
        var handler = new UpdateOllamaSettingsHandler(alice);

        await handler.Handle(new UpdateOllamaSettingsRequest("https://api.openai.com", "sk-alice", 8192, 0.3),
            CancellationToken.None);
        await handler.Handle(new UpdateOllamaSettingsRequest("https://api.openai.com", null, 8192, 0.9),
            CancellationToken.None);

        (await alice.GetOllamaAsync(CancellationToken.None)).ApiKey.Should().Be("sk-alice");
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
