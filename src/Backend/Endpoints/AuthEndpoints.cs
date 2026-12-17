using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.Infrastructure.Auth;

namespace NauAssist.Backend.Endpoints;

/// <summary>
/// BFF-Endpoints für den serverseitigen OIDC-Flow (nur gemappt, wenn Auth an).
/// Login löst den Keycloak-Redirect aus, Logout beendet Cookie- und SSO-Session,
/// /auth/me liefert dem Frontend den Login-Status.
/// </summary>
public static class AuthEndpoints
{
    public const string LoginPath = "/auth/login";

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/auth");

        group.MapGet("/login", (HttpContext ctx) =>
        {
            var returnUrl = ctx.Request.Query["returnUrl"].FirstOrDefault() ?? "/";
            if (!IsLocalUrl(returnUrl))
            {
                returnUrl = "/";
            }

            var props = new AuthenticationProperties { RedirectUri = returnUrl, IsPersistent = true };
            return Results.Challenge(props, [OpenIdConnectDefaults.AuthenticationScheme]);
        }).AllowAnonymous();

        group.MapPost("/logout", async (HttpContext ctx) =>
        {
            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            await ctx.SignOutAsync(OpenIdConnectDefaults.AuthenticationScheme, new AuthenticationProperties
            {
                RedirectUri = "/",
            });
        }).AllowAnonymous();

        group.MapGet("/me", (ClaimsPrincipal user, IOptions<AuthOptions> auth) =>
        {
            if (user.Identity?.IsAuthenticated != true)
            {
                return Results.Ok(new MeDto(false, null, null, null, false));
            }

            return Results.Ok(new MeDto(
                IsAuthenticated: true,
                Sub: user.FindFirstValue("sub"),
                Username: user.FindFirstValue("preferred_username"),
                Email: user.FindFirstValue("email"),
                IsAdmin: AdminAccess.IsAdmin(user, auth.Value)));
        }).AllowAnonymous();

        return app;
    }

    /// <summary>
    /// Open-Redirect-Guard: nur Pfade auf der eigenen Origin. Lehnt absolute und
    /// protokoll-relative URLs ab — auch die Varianten <c>/\host</c> und Steuerzeichen,
    /// die Browser zu <c>//host</c> normalisieren.
    /// </summary>
    internal static bool IsLocalUrl(string? url)
    {
        if (string.IsNullOrEmpty(url) || url[0] != '/') return false;
        if (url.Length > 1 && (url[1] == '/' || url[1] == '\\')) return false;
        foreach (var c in url)
        {
            if (char.IsControl(c) || c == '\\') return false;
        }
        return true;
    }

    private sealed record MeDto(bool IsAuthenticated, string? Sub, string? Username, string? Email, bool IsAdmin);
}
