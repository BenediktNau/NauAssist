using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.Infrastructure.Persistence;
using NauAssist.Backend.Features.Infrastructure.Auth;
using AwesomeAssertions;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Settings;

public sealed class AppSettingsRepositoryGoogleCredentialsTests
{
    [Fact]
    public async Task GetGoogleCredentials_FreshDb_ReturnsNull()
    {
        using var db = new TempSqliteDb();
        var repo = new AppSettingsRepository(db.AppDb, new UserContextHolder());

        var creds = await repo.GetGoogleCredentialsAsync(CancellationToken.None);

        creds.Should().BeNull();
    }

    [Fact]
    public async Task SetThenGet_Roundtrips()
    {
        using var db = new TempSqliteDb();
        var repo = new AppSettingsRepository(db.AppDb, new UserContextHolder());

        await repo.SetGoogleCredentialsAsync(
            new GoogleCredentials("123.apps.googleusercontent.com", "GOCSPX-secret"),
            CancellationToken.None);

        var loaded = await repo.GetGoogleCredentialsAsync(CancellationToken.None);

        loaded.Should().NotBeNull();
        loaded!.ClientId.Should().Be("123.apps.googleusercontent.com");
        loaded.ClientSecret.Should().Be("GOCSPX-secret");
    }

    [Fact]
    public async Task SetGoogleCredentials_ClearsExistingOauthTokens()
    {
        using var db = new TempSqliteDb();
        var repo = new AppSettingsRepository(db.AppDb, new UserContextHolder());

        await using (var ctx = db.AppDb.CreateContext())
        {
            ctx.GoogleOAuth.Add(new GoogleOAuthRow { Key = "test-key", Value = [0], UpdatedAt = DateTimeOffset.UtcNow });
            await ctx.SaveChangesAsync();
        }

        await repo.SetGoogleCredentialsAsync(
            new GoogleCredentials("new-id", "new-secret"),
            CancellationToken.None);

        await using (var ctx = db.AppDb.CreateContext())
        {
            (await ctx.GoogleOAuth.CountAsync()).Should().Be(0);
        }
    }
}
