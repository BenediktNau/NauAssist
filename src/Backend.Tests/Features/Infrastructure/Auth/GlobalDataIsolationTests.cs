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

    [Fact]
    public async Task LlmSettings_SindProUserGetrennt_MitGlobalemFallback()
    {
        using var temp = new TempSqliteDb();
        await SetGlobalAsync(temp, ("llm.ollama.model", "gemma4:26b"), ("llm.system_prompt", "global prompt"));
        var alice = new AppSettingsRepository(temp.AppDb, User("alice"));
        var bob = new AppSettingsRepository(temp.AppDb, User("bob"));

        await alice.SetLlmAsync(new LlmSettings("gpt-5", null), CancellationToken.None);

        var a = await alice.GetLlmAsync(CancellationToken.None);
        a.OllamaModel.Should().Be("gpt-5");
        a.SystemPrompt.Should().BeNull("ein leerer eigener Prompt überschreibt den globalen");
        var b = await bob.GetLlmAsync(CancellationToken.None);
        b.OllamaModel.Should().Be("gemma4:26b");
        b.SystemPrompt.Should().Be("global prompt");
    }

    [Fact]
    public async Task OllamaSettings_SindProUserGetrennt_MitGlobalemFallback()
    {
        using var temp = new TempSqliteDb();
        await SetGlobalAsync(temp, ("ollama.host", "http://ollama.lan:11434"), ("ollama.num_ctx", "16384"));
        var alice = new AppSettingsRepository(temp.AppDb, User("alice"));
        var bob = new AppSettingsRepository(temp.AppDb, User("bob"));

        await alice.SetOllamaAsync(
            new OllamaUserSettings("https://api.openai.com", "sk-alice", 8192, 0.7), CancellationToken.None);

        var a = await alice.GetOllamaAsync(CancellationToken.None);
        a.Host.Should().Be("https://api.openai.com");
        a.ApiKey.Should().Be("sk-alice");
        a.NumCtx.Should().Be(8192);
        a.Temperature.Should().Be(0.7);
        var b = await bob.GetOllamaAsync(CancellationToken.None);
        b.Host.Should().Be("http://ollama.lan:11434");
        b.ApiKey.Should().BeNull();
        b.NumCtx.Should().Be(16384);
    }

    [Fact]
    public async Task OllamaApiKey_GehtNieAnFremdenHost()
    {
        using var temp = new TempSqliteDb();
        await SetGlobalAsync(temp, ("ollama.host", "http://ollama.lan:11434"), ("ollama.api_key", "operator-key"));
        var alice = new AppSettingsRepository(temp.AppDb, User("alice"));

        await alice.SetOllamaAsync(
            new OllamaUserSettings("http://alice-home:11434", null, 16384, 0.3), CancellationToken.None);

        var a = await alice.GetOllamaAsync(CancellationToken.None);
        a.Host.Should().Be("http://alice-home:11434");
        a.ApiKey.Should().BeNull("der Betreiber-Key darf nie an einen vom User eingetragenen Host gehen");
    }

    [Fact]
    public async Task OllamaApiKey_GlobalerKeyFuerGlobalenHost()
    {
        using var temp = new TempSqliteDb();
        await SetGlobalAsync(temp, ("ollama.host", "http://ollama.lan:11434"), ("ollama.api_key", "operator-key"));
        var bob = new AppSettingsRepository(temp.AppDb, User("bob"));

        var b = await bob.GetOllamaAsync(CancellationToken.None);
        b.Host.Should().Be("http://ollama.lan:11434");
        b.ApiKey.Should().Be("operator-key");
    }

    [Fact]
    public async Task OllamaApiKey_UeberHandler_WirdNieInFremdenHostKopiert()
    {
        using var temp = new TempSqliteDb();
        await SetGlobalAsync(temp, ("ollama.host", "http://ollama.lan:11434"), ("ollama.api_key", "operator-key"));
        var alice = new AppSettingsRepository(temp.AppDb, User("alice"));
        var handler = new UpdateOllamaSettingsHandler(alice);

        // Erst nur die Temperatur speichern (UI schickt apiKey=null = "unverändert") ...
        (await handler.Handle(new UpdateOllamaSettingsRequest("http://ollama.lan:11434", null, 16384, 0.5),
            CancellationToken.None)).Ok.Should().BeTrue();
        (await alice.GetOllamaAsync(CancellationToken.None)).ApiKey
            .Should().Be("operator-key", "auf dem Betreiber-Host gilt weiter der Betreiber-Key");

        // ... dann den Host auf einen eigenen Server ändern.
        (await handler.Handle(new UpdateOllamaSettingsRequest("http://alice-home:11434", null, 16384, 0.5),
            CancellationToken.None)).Ok.Should().BeTrue();
        (await alice.GetOllamaAsync(CancellationToken.None)).ApiKey
            .Should().BeNull("der Betreiber-Key darf nie an einen fremden Host gehen");
    }

    [Fact]
    public async Task OllamaApiKey_EigenerKeyBleibtBeiNullErhalten()
    {
        using var temp = new TempSqliteDb();
        var alice = new AppSettingsRepository(temp.AppDb, User("alice"));
        var handler = new UpdateOllamaSettingsHandler(alice);

        await handler.Handle(new UpdateOllamaSettingsRequest("https://api.openai.com", "sk-alice", 8192, 0.3),
            CancellationToken.None);
        await handler.Handle(new UpdateOllamaSettingsRequest("https://api.openai.com", null, 8192, 0.9),
            CancellationToken.None);

        (await alice.GetOllamaAsync(CancellationToken.None)).ApiKey.Should().Be("sk-alice");
    }

    [Fact]
    public async Task OllamaApiKey_BetreiberHostMitSchraegstrich_BehaeltBetreiberKey()
    {
        using var temp = new TempSqliteDb();
        await SetGlobalAsync(temp, ("ollama.host", "http://ollama.lan:11434"), ("ollama.api_key", "operator-key"));
        var alice = new AppSettingsRepository(temp.AppDb, User("alice"));
        await alice.SetOllamaAsync(new OllamaUserSettings("http://ollama.lan:11434/", null, 16384, 0.3), CancellationToken.None);

        (await alice.GetOllamaAsync(CancellationToken.None)).ApiKey.Should().Be("operator-key");
    }

    [Fact]
    public async Task OllamaSettings_NennenDenBetreiberHost()
    {
        using var temp = new TempSqliteDb();
        await SetGlobalAsync(temp, ("ollama.host", "http://ollama.lan:11434"));
        var alice = new AppSettingsRepository(temp.AppDb, User("alice"));
        await alice.SetOllamaAsync(new OllamaUserSettings("https://api.openai.com", null, 8192, 0.3), CancellationToken.None);

        (await alice.GetOllamaAsync(CancellationToken.None)).OperatorHost.Should().Be("http://ollama.lan:11434");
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
