using Microsoft.Extensions.Caching.Memory;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Mail.Client;

namespace NauAssist.Backend.Endpoints;

/// <summary>„Mit Microsoft anmelden“ für Outlook-Postfächer.</summary>
public static class MicrosoftMailEndpoints
{
    private const string CallbackPath = "/api/mail/microsoft/callback";
    private static readonly TimeSpan LoginTime = TimeSpan.FromMinutes(15);

    public static void MapMicrosoftMailEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/mail/microsoft", async (HttpContext http, MicrosoftOAuth oauth, CancellationToken ct) =>
            Results.Ok(new { ClientId = await oauth.GetClientIdAsync(ct), RedirectUri = RedirectUri(http) }));

        app.MapPut("/api/mail/microsoft", async (ClientPayload body, MicrosoftOAuth oauth, CancellationToken ct) =>
        {
            if (!Guid.TryParse(body.ClientId?.Trim(), out var id))
            {
                return Results.BadRequest(new { error = "Das ist keine Anwendungs-ID. Sie sieht so aus: 1a2b3c4d-1234-5678-9abc-1a2b3c4d5e6f." });
            }
            await oauth.SetClientIdAsync(id.ToString(), ct);
            return Results.NoContent();
        }).RequireAdmin();

        app.MapPost("/api/mail/microsoft/start", async (
            StartPayload body, HttpContext http, MicrosoftOAuth oauth, IMemoryCache cache, IUserContext user, CancellationToken ct) =>
        {
            var email = body.Email?.Trim() ?? "";
            if (!MailComposer.IsAddress(email)) return Results.BadRequest(new { error = "Bitte eine gültige E-Mail-Adresse angeben." });
            if (await oauth.GetClientIdAsync(ct) is not { } clientId)
            {
                return Results.BadRequest(new { error = "Die Anmeldung mit Microsoft ist noch nicht eingerichtet." });
            }
            var login = new PendingLogin(user.UserId, email, body.DisplayName?.Trim(), clientId, RedirectUri(http), MicrosoftOAuth.NewSecret());
            var state = MicrosoftOAuth.NewSecret();
            cache.Set(Key(state), login, LoginTime);
            return Results.Ok(new { Url = MicrosoftOAuth.LoginUrl(clientId, email, login.RedirectUri, state, login.Verifier) });
        });

        // Hierher schickt Microsoft den Browser zurück; das Ergebnis zeigt die App in den Einstellungen.
        app.MapGet(CallbackPath, async (
            string? code, string? state, string? error, string? error_description,
            MicrosoftOAuth oauth, IImapProbe imap, IMemoryCache cache, IUserContext user, SourceAccountRepository accounts,
            Func<DateTimeOffset> clock, ILoggerFactory loggers, CancellationToken ct) =>
        {
            var logger = loggers.CreateLogger("MicrosoftMail");
            if (state is null || !cache.TryGetValue<PendingLogin>(Key(state), out var login) || login!.UserId != user.UserId)
            {
                return Back("expired");
            }
            cache.Remove(Key(state));
            if (code is null)
            {
                var reason = MicrosoftOAuth.ErrorCode(error, error_description);
                logger.LogWarning("Microsoft-Anmeldung nicht abgeschlossen: {Reason} {Details}", reason, error_description);
                return Back(Result(reason));
            }

            ImapCredentials creds;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(40));
                var signIn = await oauth.RedeemAsync(login.ClientId, login.Email, code, login.RedirectUri, login.Verifier, timeout.Token);
                creds = ImapCredentials.ForMicrosoft(login.Email, signIn, null);
                // Beweist auch, dass der Nutzer sich mit einem Konto angemeldet hat, dem das Postfach gehört.
                await imap.ListFoldersAsync(creds, timeout.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Microsoft-Postfach konnte nicht verbunden werden.");
                return Back(ex switch
                {
                    MicrosoftOAuthException oauthError => Result(oauthError.Code),
                    MailKit.Security.AuthenticationException => "mailbox",
                    _ => "unreachable",
                });
            }

            var existing = (await accounts.ListAsync(ImapObserver.SourceKey, ct))
                .Select(a => (a.Id, Creds: TryParse(a.CredentialsJson)))
                .FirstOrDefault(a => login.Email.Equals(a.Creds?.Username, StringComparison.OrdinalIgnoreCase));
            if (existing.Creds is { } before)
            {
                creds = creds with { FromName = before.FromName, FromAddress = before.FromAddress };
                await accounts.UpdateAsync(existing.Id, null, creds.ToJson(), null, true, clock(), ct);
            }
            else
            {
                await accounts.AddAsync(ImapObserver.SourceKey,
                    string.IsNullOrEmpty(login.DisplayName) ? login.Email : login.DisplayName, creds.ToJson(), [], clock(), ct);
            }
            return Back("ok");
        });
    }

    /// <summary>Was der Nutzer tun kann, hängt an diesen wenigen Fällen.</summary>
    private static string Result(string code) => code switch
    {
        "access_denied" or "AADSTS65004" => "cancelled",
        "AADSTS65001" or "AADSTS90094" or "AADSTS90095" or "AADSTS650051" or "AADSTS50105" => "consent",
        "AADSTS7000218" or "AADSTS700016" or "AADSTS50011" or "AADSTS9002327" or "unauthorized_client" => "setup",
        _ => "failed",
    };

    private static IResult Back(string result) => Results.Redirect($"/?microsoft={result}");

    private static string RedirectUri(HttpContext http) => $"{http.Request.Scheme}://{http.Request.Host}{CallbackPath}";

    private static string Key(string state) => $"microsoft-login:{state}";

    private static ImapCredentials? TryParse(string json)
    {
        try { return ImapCredentials.Parse(json); }
        catch (Exception ex) when (ex is ArgumentException or System.Text.Json.JsonException) { return null; }
    }

    private sealed record PendingLogin(string UserId, string Email, string? DisplayName, string ClientId, string RedirectUri, string Verifier);

    public sealed record ClientPayload(string? ClientId);

    public sealed record StartPayload(string? Email, string? DisplayName);
}
