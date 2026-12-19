using System.Text.Json;
using Google.Apis.Auth.OAuth2.Responses;
using Microsoft.Extensions.Options;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;
using NauAssist.Backend.Features.AutonomousAgent.Sources.WhatsApp;
using NauAssist.Backend.Features.Calendar.CalDav;
using NauAssist.Backend.Features.Calendar.Google;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Infrastructure.Security;
using NauAssist.Backend.Features.Settings;

namespace NauAssist.Backend.Endpoints;

/// <summary>
/// Stand der Einrichtung des aktuellen Nutzers und die Einrichtungs-Schritte, die mehrere Bereiche
/// zugleich betreffen (Mailcow-Konto = Mail + Kalender).
/// </summary>
public static class SetupEndpoints
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    public static void MapSetupEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/setup/status", async (
            IAppSettingsRepository settings,
            SourceAccountRepository accounts,
            SqliteDataStore tokens,
            IUserContext user,
            CancellationToken ct) =>
        {
            var provider = await settings.GetCalendarProviderAsync(ct);
            var calendarConnected = provider == CalendarProviderKind.CalDav
                ? await settings.GetCalDavAsync(ct) is not null
                : await tokens.GetAsync<TokenResponse>(user.UserId) is not null;
            var mail = await accounts.ListEnabledAsync(ImapObserver.SourceKey, ct);
            var whatsApp = await accounts.ListEnabledAsync(WhatsAppObserver.SourceKey, ct);
            return Results.Ok(new SetupStatusDto(
                await settings.IsLlmConfiguredAsync(ct),
                provider == CalendarProviderKind.CalDav ? "caldav" : "google",
                calendarConnected,
                mail.Count > 0,
                whatsApp.Count > 0));
        });

        app.MapPost("/api/setup/mailcow", async (
            MailcowPayload body,
            IImapProbe imap,
            IHttpClientFactory httpFactory,
            IOptions<AuthOptions> auth,
            IOptions<NetworkOptions> network,
            IAppSettingsRepository settings,
            SourceAccountRepository accounts,
            Func<DateTimeOffset> clock,
            ILogger<MailcowPayload> logger,
            CancellationToken ct) =>
        {
            var server = NormalizeServer(body.Server);
            var email = body.Email?.Trim() ?? "";
            if (server is null) return Error("Bitte nur den Servernamen angeben, z. B. mail.example.org.", null);
            if (!email.Contains('@') || email.Length < 3) return Error("Bitte eine gültige E-Mail-Adresse angeben.", null);
            if (string.IsNullOrEmpty(body.Password)) return Error("Bitte das Passwort angeben.", null);

            var creds = new ImapCredentials
            {
                ImapHost = server, ImapPort = 993, ImapSsl = true,
                SmtpHost = server, SmtpPort = 587, SmtpStartTls = true,
                Username = email, Password = body.Password,
            };
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                await imap.ListFoldersAsync(creds, timeout.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Mailcow-Einrichtung: IMAP-Login an {Server} fehlgeschlagen.", server);
                return Error("Anmeldung am Mail-Server fehlgeschlagen: " + SafeError.Describe(ex), "mail");
            }

            var home = new Uri($"https://{server}/SOGo/dav/{email}/Calendar/");
            string? calendarUrl;
            try
            {
                var http = httpFactory.CreateClient(LlmHttp.ClientNameFor(home.AbsoluteUri, network.Value, auth.Value.Enabled));
                http.Timeout = TimeSpan.FromSeconds(15);
                calendarUrl = await CalDavClient.DiscoverCalendarAsync(http, home, email, body.Password, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Mailcow-Einrichtung: CalDAV an {Server} fehlgeschlagen.", server);
                return Error(ex is NotAuthenticatedException
                    ? "Der Kalender hat die Anmeldung abgelehnt."
                    : "Kalender nicht erreichbar: " + SafeError.Describe(ex), "calendar");
            }
            if (calendarUrl is null) return Error("Auf dem Server wurde kein Kalender gefunden.", "calendar");

            // Erst jetzt speichern: beides hat geklappt.
            var credentialsJson = JsonSerializer.Serialize(creds, WebJson);
            var now = clock();
            var existing = (await accounts.ListAsync(ImapObserver.SourceKey, ct))
                .FirstOrDefault(a => SameUser(a.CredentialsJson, email));
            if (existing is null)
            {
                await accounts.AddAsync(ImapObserver.SourceKey, email, credentialsJson, ["INBOX"], now, ct);
            }
            else
            {
                await accounts.UpdateAsync(existing.Id, null, credentialsJson, null, true, now, ct);
            }
            await settings.SetCalDavAsync(new CalDavSettings(calendarUrl, email, body.Password), ct);
            return Results.Ok(new { ok = true });
        });

        app.MapPut("/api/settings/calendar/provider", async (
            CalendarProviderPayload body,
            IHttpClientFactory httpFactory,
            IOptions<AuthOptions> auth,
            IOptions<NetworkOptions> network,
            IAppSettingsRepository settings,
            ILogger<CalendarProviderPayload> logger,
            CancellationToken ct) =>
        {
            if (string.Equals(body.Provider, "google", StringComparison.OrdinalIgnoreCase))
            {
                await settings.SetCalendarProviderAsync(CalendarProviderKind.Google, ct);
                return Results.NoContent();
            }
            if (!string.Equals(body.Provider, "caldav", StringComparison.OrdinalIgnoreCase))
            {
                return Error("Unbekannter Kalender-Anbieter.", null);
            }

            if (!Uri.TryCreate(body.Url?.Trim(), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
            {
                return Error("Bitte eine https-Adresse des Kalenders angeben.", "calendar");
            }
            var username = body.Username?.Trim() ?? "";
            var password = body.Password;
            if (string.IsNullOrEmpty(password))
            {
                // Gespeichertes Passwort nur an denselben Server – sonst ginge es an einen fremden Host.
                password = (await settings.GetCalDavAsync(ct)) is { } stored
                    && stored.Username == username
                    && Uri.TryCreate(stored.Url, UriKind.Absolute, out var storedUrl)
                    && storedUrl.Scheme == url.Scheme
                    && string.Equals(storedUrl.Authority, url.Authority, StringComparison.OrdinalIgnoreCase)
                        ? stored.Password
                        : null;
            }
            if (username.Length == 0 || string.IsNullOrEmpty(password))
            {
                return Error("Bitte Benutzername und Passwort angeben.", "calendar");
            }

            var candidate = new CalDavSettings(url.AbsoluteUri, username, password);
            try
            {
                var http = httpFactory.CreateClient(LlmHttp.ClientNameFor(url.AbsoluteUri, network.Value, auth.Value.Enabled));
                http.Timeout = TimeSpan.FromSeconds(15);
                var now = DateTimeOffset.UtcNow;
                await new CalDavClient(http, candidate).QueryAsync(now, now.AddDays(1), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "CalDAV-Prüfung gegen {Host} fehlgeschlagen.", url.Host);
                return Error(ex is NotAuthenticatedException
                    ? "Der Kalender hat die Anmeldung abgelehnt."
                    : "Kalender nicht erreichbar: " + SafeError.Describe(ex), "calendar");
            }

            await settings.SetCalDavAsync(candidate, ct);
            return Results.NoContent();
        });
    }

    /// <summary>Servername ohne Schema/Slash; null, wenn Pfad, Port-Unsinn oder kein gültiger Hostname.</summary>
    private static string? NormalizeServer(string? raw)
    {
        var s = raw?.Trim() ?? "";
        if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = s[8..];
        s = s.TrimEnd('/');
        if (s.Length == 0 || s.Contains('/') || s.Contains(':') || s.Contains('@')) return null;
        return Uri.CheckHostName(s) is UriHostNameType.Dns or UriHostNameType.IPv4 ? s.ToLowerInvariant() : null;
    }

    private static bool SameUser(string credentialsJson, string email)
    {
        try { return string.Equals(ImapCredentials.Parse(credentialsJson).Username, email, StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
        catch (JsonException) { return false; }
    }

    private static IResult Error(string error, string? part) => Results.BadRequest(new { error, part });

    public sealed record MailcowPayload(string? Server, string? Email, string? Password);
    public sealed record CalendarProviderPayload(string? Provider, string? Url, string? Username, string? Password);
    private sealed record SetupStatusDto(
        bool LlmConfigured, string CalendarProvider, bool CalendarConnected, bool MailConfigured, bool WhatsAppConnected);
}
