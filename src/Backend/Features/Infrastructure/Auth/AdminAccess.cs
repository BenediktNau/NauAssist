using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace NauAssist.Backend.Features.Infrastructure.Auth;

/// <summary>
/// Admin-Prüfung für instanzweite Einstellungen (LLM-Host/-Key, System-Prompt,
/// Google-OAuth-Client). Diese Werte wirken auf ALLE User — ein normaler User könnte sonst
/// z.B. den LLM-Host auf einen eigenen Server umbiegen und fremde Prompts mitlesen.
/// <list type="bullet">
///   <item>Auth aus (Single-User): jeder Request ist Admin.</item>
///   <item>Auth an: der User braucht die Keycloak-Realm-Rolle <see cref="AuthOptions.AdminRole"/>.</item>
/// </list>
/// </summary>
public static class AdminAccess
{
    public const string RoleClaimType = "role";

    public static bool IsAdmin(HttpContext ctx)
    {
        var auth = ctx.RequestServices.GetRequiredService<IOptions<AuthOptions>>().Value;
        return IsAdmin(ctx.User, auth);
    }

    public static bool IsAdmin(ClaimsPrincipal user, AuthOptions auth)
    {
        if (!auth.Enabled) return true;
        return user.Identity?.IsAuthenticated == true
               && user.HasClaim(RoleClaimType, auth.AdminRole);
    }

    public static IResult Forbidden() =>
        Results.Json(new { error = "admin_required" }, statusCode: StatusCodes.Status403Forbidden);

    /// <summary>Endpoint-Filter: 403, wenn der Aufrufer kein Admin ist.</summary>
    public static TBuilder RequireAdmin<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
            IsAdmin(context.HttpContext) ? await next(context) : Forbidden());

    /// <summary>
    /// Liest die Realm-Rollen aus dem Keycloak-Access-Token (<c>realm_access.roles</c>).
    /// Keycloak legt Rollen standardmäßig nur dort ab, nicht im ID-Token/UserInfo. Das Token
    /// kommt direkt vom Token-Endpoint (Backchannel, TLS/internes Netz) — die Signatur wird
    /// hier deshalb nicht erneut geprüft.
    /// </summary>
    public static IReadOnlyList<string> ReadRealmRoles(string? accessToken)
    {
        if (string.IsNullOrEmpty(accessToken)) return [];

        var parts = accessToken.Split('.');
        if (parts.Length < 2) return [];

        try
        {
            using var doc = JsonDocument.Parse(Base64UrlDecode(parts[1]));
            if (!doc.RootElement.TryGetProperty("realm_access", out var realmAccess)
                || realmAccess.ValueKind != JsonValueKind.Object
                || !realmAccess.TryGetProperty("roles", out var roles)
                || roles.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            return roles.EnumerateArray()
                .Where(r => r.ValueKind == JsonValueKind.String)
                .Select(r => r.GetString()!)
                .ToList();
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return [];
        }
    }

    private static byte[] Base64UrlDecode(string value)
    {
        var s = value.Replace('-', '+').Replace('_', '/');
        s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        return Convert.FromBase64String(s);
    }
}
