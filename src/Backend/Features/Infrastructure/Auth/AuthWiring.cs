using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using System.Security.Claims;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace NauAssist.Backend.Features.Infrastructure.Auth;

/// <summary>
/// BFF-Pattern (wie Abrechner): Cookie-Session + serverseitiger OIDC-Code-Flow
/// gegen Keycloak. Der Browser bekommt nie ein Token, nur das HttpOnly-Cookie.
/// Wird nur registriert, wenn <see cref="AuthOptions.Enabled"/> — sonst verhält
/// sich die App exakt wie im Single-User-Betrieb.
/// </summary>
public static class AuthWiring
{
    public const string SessionCookieName = "nauassist.session";

    public static void AddBffAuth(this WebApplicationBuilder builder, AuthOptions auth)
    {
        auth.Validate(builder.Environment.IsDevelopment());

        var cookieSecurePolicy = auth.SecureCookies
            ? CookieSecurePolicy.Always
            : CookieSecurePolicy.SameAsRequest;

        builder.Services.AddAuthentication(options =>
        {
            options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
            options.DefaultSignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        })
        .AddCookie(options =>
        {
            options.Cookie.Name = SessionCookieName;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            // Default: Secure-Cookie erzwingen. Nur für lokale HTTP-Entwicklung per
            // Auth__SecureCookies=false abschaltbar.
            options.Cookie.SecurePolicy = cookieSecurePolicy;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = true;
            // API-Calls bekommen 401/403 statt HTML-Redirects — das Frontend
            // entscheidet selbst, wann es auf /auth/login umleitet.
            options.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
        })
        .AddOpenIdConnect(options =>
        {
            options.Authority = auth.IssuerUrl;
            options.ClientId = auth.ClientId;
            options.ClientSecret = auth.ClientSecret;
            options.ResponseType = OpenIdConnectResponseType.Code;
            options.SaveTokens = true;
            options.GetClaimsFromUserInfoEndpoint = true;
            options.MapInboundClaims = false; // sub bleibt sub
            options.TokenValidationParameters.NameClaimType = "preferred_username";
            options.RequireHttpsMetadata = auth.RequireHttpsMetadata;

            // Keycloak kann kein PAR; .NET 10 aktiviert es sonst automatisch → 405.
            options.PushedAuthorizationBehavior = PushedAuthorizationBehavior.Disable;

            // Correlation-/Nonce-Cookie sind per Default SameSite=None und damit nur
            // über HTTPS gültig — lokal über HTTP verwirft der Browser sie, der
            // Callback findet sie nicht mehr → "Correlation failed". Lax reicht für
            // den Code-Flow (GET-Callback ist Top-Level-Navigation) und funktioniert
            // sowohl lokal (HTTP) als auch hinter dem Proxy (HTTPS).
            options.CorrelationCookie.SameSite = SameSiteMode.Lax;
            options.CorrelationCookie.SecurePolicy = cookieSecurePolicy;
            options.NonceCookie.SameSite = SameSiteMode.Lax;
            options.NonceCookie.SecurePolicy = cookieSecurePolicy;

            // Realm-Rollen aus dem Access-Token als "role"-Claims in die Cookie-Identität
            // übernehmen (Admin-Prüfung für instanzweite Settings, siehe AdminAccess).
            options.Events.OnTokenValidated = context =>
            {
                if (context.Principal?.Identity is ClaimsIdentity identity)
                {
                    foreach (var role in AdminAccess.ReadRealmRoles(context.TokenEndpointResponse?.AccessToken))
                    {
                        if (!identity.HasClaim(AdminAccess.RoleClaimType, role))
                        {
                            identity.AddClaim(new Claim(AdminAccess.RoleClaimType, role));
                        }
                    }
                }
                return Task.CompletedTask;
            };

            options.Scope.Clear();
            options.Scope.Add("openid");
            options.Scope.Add("profile");
            options.Scope.Add("email");

            // Backchannel übers interne Compose-Netz statt Hairpin durch den Proxy.
            if (!string.IsNullOrEmpty(auth.InternalUrl))
            {
                var internalIssuer = $"{auth.InternalUrl.TrimEnd('/')}/realms/{auth.Realm}";
                options.MetadataAddress = $"{internalIssuer}/.well-known/openid-configuration";
                options.RequireHttpsMetadata = false;
                options.BackchannelHttpHandler =
                    new KeycloakBackchannelHandler(auth.IssuerUrl, internalIssuer);
                // Keycloak stellt Tokens mit der öffentlichen Issuer-URL aus.
                options.TokenValidationParameters.ValidIssuer = auth.IssuerUrl;
            }
        });

        // Alles erfordert Login — Ausnahmen (health, capabilities, /auth/*,
        // Frontend-Fallback) tragen explizit AllowAnonymous. Die Policy nennt das
        // Cookie-Schema explizit, damit unauthentifizierte API-Calls im 401-Pfad
        // des Cookie-Handlers landen statt im OIDC-Redirect (Default-Challenge).
        builder.Services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder(
                    CookieAuthenticationDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser()
                .Build());
    }

    public static void UseBffAuth(this WebApplication app)
    {
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseMiddleware<UserContextMiddleware>();
    }
}
