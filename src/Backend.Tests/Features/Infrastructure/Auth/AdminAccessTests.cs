using System.Security.Claims;
using System.Text;
using AwesomeAssertions;
using NauAssist.Backend.Endpoints;
using NauAssist.Backend.Features.Infrastructure.Auth;

namespace NauAssist.Backend.Tests.Features.Infrastructure.Auth;

public sealed class AdminAccessTests
{
    private static string FakeJwt(string payloadJson)
    {
        static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{B64("""{"alg":"none"}""")}.{B64(payloadJson)}.sig";
    }

    private static ClaimsPrincipal User(params string[] roles)
    {
        var identity = new ClaimsIdentity("test");
        identity.AddClaim(new Claim("sub", "alice"));
        foreach (var r in roles) identity.AddClaim(new Claim(AdminAccess.RoleClaimType, r));
        return new ClaimsPrincipal(identity);
    }

    [Fact]
    public void ReadRealmRoles_LiestRollenAusAccessToken()
    {
        var token = FakeJwt("""{"sub":"x","realm_access":{"roles":["nauassist-admin","offline_access"]}}""");

        AdminAccess.ReadRealmRoles(token).Should().BeEquivalentTo("nauassist-admin", "offline_access");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("kein-jwt")]
    [InlineData("a.!!!kaputt!!!.c")]
    public void ReadRealmRoles_KaputtesToken_LiefertLeer(string? token)
    {
        AdminAccess.ReadRealmRoles(token).Should().BeEmpty();
    }

    [Fact]
    public void ReadRealmRoles_OhneRealmAccess_LiefertLeer()
    {
        AdminAccess.ReadRealmRoles(FakeJwt("""{"sub":"x"}""")).Should().BeEmpty();
    }

    [Fact]
    public void IsAdmin_AuthAus_IstImmerAdmin()
    {
        AdminAccess.IsAdmin(new ClaimsPrincipal(new ClaimsIdentity()), new AuthOptions { Enabled = false })
            .Should().BeTrue();
    }

    [Fact]
    public void IsAdmin_AuthAn_NurMitRolle()
    {
        var auth = new AuthOptions { Enabled = true };

        AdminAccess.IsAdmin(User("nauassist-admin"), auth).Should().BeTrue();
        AdminAccess.IsAdmin(User("irgendwas"), auth).Should().BeFalse();
        AdminAccess.IsAdmin(User(), auth).Should().BeFalse();
        AdminAccess.IsAdmin(new ClaimsPrincipal(new ClaimsIdentity()), auth).Should().BeFalse();
    }

    [Fact]
    public void Validate_LehntBekanntesDevSecretAusserhalbDevelopmentAb()
    {
        var auth = new AuthOptions
        {
            Enabled = true, Authority = "https://auth.example.com", ClientSecret = "nauassist-dev-secret",
        };

        var act = () => auth.Validate(isDevelopment: false);

        act.Should().Throw<InvalidOperationException>();
        auth.Validate(isDevelopment: true); // lokal weiterhin erlaubt
    }

    [Theory]
    [InlineData("/", true)]
    [InlineData("/kalender?x=1", true)]
    [InlineData("//evil.example", false)]
    [InlineData("/\\evil.example", false)]
    [InlineData("/pfad\\x", false)]
    [InlineData("https://evil.example", false)]
    [InlineData("evil.example", false)]
    [InlineData("/a\tb", false)]
    [InlineData("", false)]
    public void IsLocalUrl_AkzeptiertNurLokalePfade(string url, bool expected)
    {
        AuthEndpoints.IsLocalUrl(url).Should().Be(expected);
    }
}
