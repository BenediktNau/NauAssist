using AwesomeAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Security;
using NauAssist.Backend.Features.Settings;
using NauAssist.Backend.Tests.Helpers;

namespace NauAssist.Backend.Tests.Features.Settings;

public sealed class AppSettingsRepositoryCalDavTests
{
    private static AppSettingsRepository Repo(TempSqliteDb db, string user, ISecretProtector? secrets = null)
    {
        var ctx = new UserContextHolder();
        ctx.Set(user);
        return new AppSettingsRepository(db.AppDb, ctx, secrets);
    }

    [Fact]
    public async Task Default_IstGoogle()
    {
        using var db = new TempSqliteDb();
        var repo = Repo(db, "alice");

        (await repo.GetCalendarProviderAsync(CancellationToken.None)).Should().Be(CalendarProviderKind.Google);
        (await repo.GetCalDavAsync(CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task SetCalDav_Roundtrip_UndProviderCalDav()
    {
        using var db = new TempSqliteDb();
        var repo = Repo(db, "alice");

        await repo.SetCalDavAsync(new CalDavSettings("https://mail.example/SOGo/dav/a@example.org/Calendar/personal/", "a@example.org", "pw"),
            CancellationToken.None);

        (await repo.GetCalendarProviderAsync(CancellationToken.None)).Should().Be(CalendarProviderKind.CalDav);
        var s = await repo.GetCalDavAsync(CancellationToken.None);
        s.Should().Be(new CalDavSettings("https://mail.example/SOGo/dav/a@example.org/Calendar/personal/", "a@example.org", "pw"));

        await repo.SetCalendarProviderAsync(CalendarProviderKind.Google, CancellationToken.None);
        (await repo.GetCalendarProviderAsync(CancellationToken.None)).Should().Be(CalendarProviderKind.Google);
    }

    [Fact]
    public async Task CalDavPasswort_WirdVerschluesseltGespeichert()
    {
        using var db = new TempSqliteDb();
        var protector = new SecretProtector(new EphemeralDataProtectionProvider(), NullLogger<SecretProtector>.Instance);
        var repo = Repo(db, "alice", protector);

        await repo.SetCalDavAsync(new CalDavSettings("https://h/cal/", "u", "geheimes-pw"), CancellationToken.None);

        await using var ctx = db.AppDb.CreateContext();
        var raw = ctx.UserSettings.Single(r => r.UserId == "alice" && r.Key == "caldav.password").Value;
        raw.Should().StartWith(SecretProtector.Prefix);
        raw.Should().NotContain("geheimes-pw");
        (await repo.GetCalDavAsync(CancellationToken.None))!.Password.Should().Be("geheimes-pw");
    }

    [Fact]
    public async Task CalDav_IstProNutzerGetrennt()
    {
        using var db = new TempSqliteDb();
        await Repo(db, "alice").SetCalDavAsync(new CalDavSettings("https://h/cal/", "u", "pw"), CancellationToken.None);

        (await Repo(db, "bob").GetCalDavAsync(CancellationToken.None)).Should().BeNull();
        (await Repo(db, "bob").GetCalendarProviderAsync(CancellationToken.None)).Should().Be(CalendarProviderKind.Google);
    }
}
