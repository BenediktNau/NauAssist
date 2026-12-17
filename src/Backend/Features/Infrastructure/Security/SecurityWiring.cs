using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using NauAssist.Backend.Endpoints;
using NauAssist.Backend.Features.Infrastructure.Persistence;

namespace NauAssist.Backend.Features.Infrastructure.Security;

/// <summary>Bindet <c>Security</c>: Proxy-Vertrauen, Rate-Limits, Key-Ring-Pfad.</summary>
public sealed class SecurityOptions
{
    /// <summary>
    /// Netze (CIDR), aus denen <c>X-Forwarded-*</c>-Header akzeptiert werden. Default: Loopback
    /// + private Netze (Docker-/Coolify-Proxy). Von beliebigen Clients gesetzte Header werden
    /// damit ignoriert, sobald der Container direkt erreichbar ist.
    /// </summary>
    public string[] TrustedProxyNetworks { get; set; } =
    [
        "127.0.0.0/8", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7",
    ];

    /// <summary>Verzeichnis für den Data-Protection-Key-Ring. Leer ⇒ <c>&lt;DB-Verzeichnis&gt;/keys</c>.</summary>
    public string DataProtectionKeysPath { get; set; } = "";

    /// <summary>Max. Requests pro Minute und Client (User bzw. IP) über alle Endpoints.</summary>
    public int RequestsPerMinute { get; set; } = 600;

    /// <summary>Max. LLM-auslösende Requests (Chat) pro Minute und Client.</summary>
    public int LlmRequestsPerMinute { get; set; } = 30;
}

public static class SecurityWiring
{
    public static void AddSecurityHardening(this WebApplicationBuilder builder)
    {
        var options = builder.Configuration.GetSection("Security").Get<SecurityOptions>() ?? new SecurityOptions();
        builder.Services.Configure<SecurityOptions>(builder.Configuration.GetSection("Security"));

        // ── Data Protection: Key-Ring persistent ablegen ──────────────────────────
        // Ohne das liegen die Schlüssel nur im Container-Dateisystem: jeder Redeploy würde
        // alle Login-Sessions UND alle verschlüsselten Geheimnisse in der DB unbrauchbar machen.
        var dataProtection = builder.Services.AddDataProtection().SetApplicationName("NauAssist");
        if (builder.Environment.IsEnvironment("Testing"))
        {
            dataProtection.UseEphemeralDataProtectionProvider();
        }
        else
        {
            var keysPath = options.DataProtectionKeysPath;
            if (string.IsNullOrWhiteSpace(keysPath))
            {
                var persistence = builder.Configuration.GetSection("Persistence").Get<PersistenceOptions>()
                                  ?? new PersistenceOptions();
                var dbDir = Path.GetDirectoryName(Path.GetFullPath(persistence.DatabasePath)) ?? ".";
                keysPath = Path.Combine(dbDir, "keys");
            }

            var keysDir = Directory.CreateDirectory(keysPath);
            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(keysDir.FullName,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            dataProtection.PersistKeysToFileSystem(keysDir);
        }

        builder.Services.AddSingleton<ISecretProtector, SecretProtector>();
        builder.Services.AddSingleton<SecretMigrator>();

        // ── Forwarded Headers nur von vertrauenswürdigen Proxys ───────────────────
        builder.Services.Configure<ForwardedHeadersOptions>(fh =>
        {
            fh.ForwardedHeaders = ForwardedHeaders.XForwardedFor
                                  | ForwardedHeaders.XForwardedProto
                                  | ForwardedHeaders.XForwardedHost;
            fh.KnownIPNetworks.Clear();
            fh.KnownProxies.Clear();
            foreach (var cidr in options.TrustedProxyNetworks)
            {
                if (System.Net.IPNetwork.TryParse(cidr, out var network))
                {
                    fh.KnownIPNetworks.Add(network);
                }
            }
        });

        // ── Rate-Limiting ─────────────────────────────────────────────────────────
        builder.Services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
                RateLimitPartition.GetFixedWindowLimiter(ClientKey(ctx), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = options.RequestsPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));

            limiter.AddPolicy(ChatEndpoints.LlmRateLimitPolicy, ctx =>
                RateLimitPartition.GetFixedWindowLimiter(ClientKey(ctx), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = options.LlmRequestsPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
        });
    }

    /// <summary>Forwarded Headers + Security-Header. Muss vor Static Files und Auth laufen.</summary>
    public static void UseSecurityHardening(this WebApplication app)
    {
        app.UseForwardedHeaders();

        app.Use(async (ctx, next) =>
        {
            var headers = ctx.Response.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "DENY";
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
            headers["Content-Security-Policy"] = ContentSecurityPolicy;
            if (ctx.Request.IsHttps)
            {
                headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
            }

            await next();
        });
    }

    /// <summary>
    /// CSP passend zum Vite-Build: Skripte nur von der eigenen Origin (kein Inline-JS),
    /// Styles zusätzlich inline (React-<c>style</c>-Attribute) und von Google Fonts,
    /// Bilder auch als <c>data:</c> (WhatsApp-QR-Code).
    /// </summary>
    internal const string ContentSecurityPolicy =
        "default-src 'self'; " +
        "script-src 'self'; " +
        "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; " +
        "font-src 'self' https://fonts.gstatic.com; " +
        "img-src 'self' data: blob:; " +
        "connect-src 'self'; " +
        "worker-src 'self'; " +
        "manifest-src 'self'; " +
        "object-src 'none'; " +
        "base-uri 'self'; " +
        "frame-ancestors 'none'";

    private static string ClientKey(HttpContext ctx)
    {
        var sub = ctx.User.FindFirst("sub")?.Value;
        if (!string.IsNullOrEmpty(sub)) return "user:" + sub;

        var ip = ctx.Connection.RemoteIpAddress;
        return "ip:" + (ip is null ? "unknown" : (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString());
    }
}
