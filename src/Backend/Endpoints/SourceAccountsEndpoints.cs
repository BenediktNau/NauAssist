using System.Text.Json;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;
using NauAssist.Backend.Features.AutonomousAgent.Sources.WhatsApp;
using NauAssist.Backend.Features.Infrastructure.Security;

namespace NauAssist.Backend.Endpoints;

public static class SourceAccountsEndpoints
{
    public static IEndpointRouteBuilder MapSourceAccountsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/source-accounts");

        group.MapGet("/", async (string? kind, SourceAccountRepository repo, CancellationToken ct) =>
        {
            var items = await repo.ListAsync(kind, ct);
            return Results.Ok(items.Select(ToDto));
        });

        group.MapGet("/{id:long}", async (long id, SourceAccountRepository repo, CancellationToken ct) =>
        {
            var a = await repo.GetAsync(id, ct);
            return a is null ? Results.NotFound() : Results.Ok(ToDto(a));
        });

        group.MapPost("/", async (
            CreateAccountPayload body,
            SourceAccountRepository repo,
            WhatsAppSessionRepository waSessions,
            Func<DateTimeOffset> clock,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Kind) || string.IsNullOrWhiteSpace(body.DisplayName))
            {
                return Results.BadRequest(new { error = "kind_and_display_name_required" });
            }

            try
            {
                // Kind-spezifische Validierung
                if (body.Kind == ImapObserver.SourceKey)
                {
                    RequirePassword(ImapCredentials.Parse(JsonSerializer.Serialize(body.Credentials)));
                }
                else if (body.Kind == WhatsAppObserver.SourceKey)
                {
                    var wa = WhatsAppCredentials.Parse(JsonSerializer.Serialize(body.Credentials));
                    // Nur Sessions, die dieser User selbst gepairt hat — sonst könnte man sich
                    // per fremder Session-ID an ein fremdes WhatsApp-Konto hängen.
                    if (!await waSessions.IsOwnedAsync(wa.SessionId, ct))
                    {
                        return Results.BadRequest(new { error = "whatsapp_session_not_owned" });
                    }
                }
                else
                {
                    return Results.BadRequest(new { error = "unknown_kind" });
                }
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }

            var credentialsJson = JsonSerializer.Serialize(body.Credentials);
            var allowlist = body.Allowlist ?? Array.Empty<string>();
            var created = await repo.AddAsync(body.Kind, body.DisplayName, credentialsJson, allowlist, clock(), ct,
                body.AllDirectChats ?? false, body.Blocklist);
            return Results.Created($"/api/source-accounts/{created.Id}", ToDto(created));
        });

        group.MapPatch("/{id:long}", async (
            long id,
            UpdateAccountPayload body,
            SourceAccountRepository repo,
            WhatsAppSessionRepository waSessions,
            Func<DateTimeOffset> clock,
            CancellationToken ct) =>
        {
            var existing = await repo.GetAsync(id, ct);
            if (existing is null) return Results.NotFound();

            string? credentialsJson = body.Credentials is null
                ? null
                : JsonSerializer.Serialize(body.Credentials);

            if (credentialsJson is not null)
            {
                try
                {
                    if (existing.Kind == ImapObserver.SourceKey)
                    {
                        RequirePassword(ImapCredentials.Parse(credentialsJson));
                    }
                    else if (existing.Kind == WhatsAppObserver.SourceKey)
                    {
                        var wa = WhatsAppCredentials.Parse(credentialsJson);
                        if (!await waSessions.IsOwnedAsync(wa.SessionId, ct))
                        {
                            return Results.BadRequest(new { error = "whatsapp_session_not_owned" });
                        }
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or JsonException)
                {
                    return Results.BadRequest(new { error = "credentials_invalid" });
                }
            }

            await repo.UpdateAsync(
                id,
                body.DisplayName,
                credentialsJson,
                body.Allowlist,
                body.Enabled,
                clock(),
                ct,
                body.AllDirectChats,
                body.Blocklist);

            var updated = await repo.GetAsync(id, ct);
            return updated is null ? Results.NotFound() : Results.Ok(ToDto(updated));
        });

        group.MapDelete("/{id:long}", async (long id, SourceAccountRepository repo, CancellationToken ct) =>
        {
            var ok = await repo.DeleteAsync(id, ct);
            return ok ? Results.NoContent() : Results.NotFound();
        });

        // IMAP-Folder listen (inline Credentials beim Anlegen).
        group.MapPost("/imap/list-folders", async (
            ListImapFoldersPayload body,
            ImapClient client,
            ILogger<ImapClient> logger,
            CancellationToken ct) => await ListImapFoldersAsync(
                () =>
                {
                    var json = JsonSerializer.Serialize(body.Credentials);
                    RequirePassword(ImapCredentials.Parse(json));
                    return Task.FromResult(json);
                },
                client,
                logger,
                ct));

        // IMAP-Folder neu laden für einen bereits gespeicherten Account.
        group.MapGet("/{id:long}/imap/folders", async (
            long id,
            SourceAccountRepository repo,
            ImapClient client,
            ILogger<ImapClient> logger,
            CancellationToken ct) =>
        {
            var account = await repo.GetAsync(id, ct);
            if (account is null) return Results.NotFound();
            if (account.Kind != ImapObserver.SourceKey)
            {
                return Results.BadRequest(new { error = "account_not_imap" });
            }
            return await ListImapFoldersAsync(() => Task.FromResult(account.CredentialsJson), client, logger, ct);
        });

        return app;
    }

    /// <summary>
    /// WhatsApp-spezifische Helfer (Kopplung per QR oder Code + Chat-Listing). Wird nur gemappt,
    /// wenn <c>AutonomousAgent:WhatsApp:Enabled</c> — dann ist auch der Sidecar-Client registriert.
    /// </summary>
    public static IEndpointRouteBuilder MapWhatsAppSourceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/source-accounts");

        // Neue Session starten → liefert sessionId + state. Eine mitgegebene sessionId wird
        // nur akzeptiert, wenn sie dem User bereits gehört (Re-Pairing); sonst vergibt der
        // Sidecar eine neue, zufällige ID.
        group.MapPost("/whatsapp/start", async (
            StartWhatsAppPayload? body,
            IWhatsAppSidecarClient client,
            WhatsAppSessionRepository sessions,
            Func<DateTimeOffset> clock,
            ILogger<WhatsAppSessionRepository> logger,
            CancellationToken ct) =>
        {
            var requested = string.IsNullOrWhiteSpace(body?.SessionId) ? null : body.SessionId;
            if (requested is not null && !await sessions.IsOwnedAsync(requested, ct))
            {
                return Results.NotFound();
            }

            try
            {
                var session = await client.CreateSessionAsync(requested, ct);
                if (!WhatsAppSessionRepository.IsValidId(session.SessionId)
                    || !await sessions.ClaimAsync(session.SessionId, clock(), ct))
                {
                    logger.LogError("Sidecar lieferte eine ungültige oder bereits vergebene Session-ID.");
                    return SidecarError();
                }
                return Results.Ok(session);
            }
            catch (Exception ex)
            {
                return SidecarError(logger, ex);
            }
        });

        // Pairing-Status pollen (QR-Data-URL bzw. Kopplungscode, Telefonnummer sobald verbunden).
        group.MapGet("/whatsapp/session/{sessionId}", async (
            string sessionId,
            IWhatsAppSidecarClient client,
            WhatsAppSessionRepository sessions,
            ILogger<WhatsAppSessionRepository> logger,
            CancellationToken ct) =>
        {
            if (!await sessions.IsOwnedAsync(sessionId, ct)) return Results.NotFound();
            try
            {
                var status = await client.GetSessionAsync(sessionId, ct);
                return status is null ? Results.NotFound() : Results.Ok(status);
            }
            catch (Exception ex)
            {
                return SidecarError(logger, ex);
            }
        });

        // Kopplungscode statt QR: für alle, die NauAssist auf dem Handy mit diesem WhatsApp einrichten.
        group.MapPost("/whatsapp/session/{sessionId}/pairing-code", async (
            string sessionId,
            PairingCodePayload? body,
            IWhatsAppSidecarClient client,
            WhatsAppSessionRepository sessions,
            ILogger<WhatsAppSessionRepository> logger,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body?.Phone) || body.Phone.Length > 40)
            {
                return Results.BadRequest(new { error = "phone_required", detail = "Bitte gib deine WhatsApp-Nummer ein." });
            }
            if (!await sessions.IsOwnedAsync(sessionId, ct)) return Results.NotFound();
            try
            {
                var pairing = await client.RequestPairingCodeAsync(sessionId, body.Phone, ct);
                if (pairing is { Code: { } code, Phone: { } phone }) return Results.Ok(new { code, phone });
                return pairing.Error == "not_found"
                    ? Results.NotFound()
                    : Results.BadRequest(new
                    {
                        error = pairing.Error,
                        detail = pairing.Error switch
                        {
                            "invalid_phone" => "Das ist keine gültige Nummer. Beispiel: +49 151 23456789",
                            "already_connected" => "WhatsApp ist schon gekoppelt.",
                            "refused" => "WhatsApp hat keinen Code vergeben. Prüfe die Nummer oder versuche es in ein paar Minuten noch einmal.",
                            _ => "WhatsApp antwortet gerade nicht. Bitte versuche es noch einmal.",
                        },
                    });
            }
            catch (Exception ex)
            {
                return SidecarError(logger, ex);
            }
        });

        // Chats für die Auswahl (inline, während des Anlegens).
        group.MapGet("/whatsapp/session/{sessionId}/chats", async (
            string sessionId,
            IWhatsAppSidecarClient client,
            WhatsAppSessionRepository sessions,
            ILogger<WhatsAppSessionRepository> logger,
            CancellationToken ct) =>
        {
            if (!await sessions.IsOwnedAsync(sessionId, ct)) return Results.NotFound();
            try
            {
                return Results.Ok(await client.ListChatsAsync(sessionId, ct));
            }
            catch (Exception ex)
            {
                return SidecarError(logger, ex);
            }
        });

        // Telefonnummer → kanonische JID (+ LID) für die manuelle Chat-Auswahl.
        group.MapPost("/whatsapp/session/{sessionId}/resolve", async (
            string sessionId,
            ResolveChatPayload? body,
            IWhatsAppSidecarClient client,
            WhatsAppSessionRepository sessions,
            ILogger<WhatsAppSessionRepository> logger,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body?.Phone) || body.Phone.Length > 40)
            {
                return Results.BadRequest(new { error = "phone_required" });
            }
            if (!await sessions.IsOwnedAsync(sessionId, ct)) return Results.NotFound();
            try
            {
                return Results.Ok(await client.ResolveChatAsync(sessionId, body.Phone, ct));
            }
            catch (Exception ex)
            {
                return SidecarError(logger, ex);
            }
        });

        // Chats für einen bereits gespeicherten Account neu laden.
        group.MapGet("/{id:long}/whatsapp/chats", async (
            long id,
            SourceAccountRepository repo,
            IWhatsAppSidecarClient client,
            WhatsAppSessionRepository sessions,
            ILogger<WhatsAppSessionRepository> logger,
            CancellationToken ct) =>
        {
            var account = await repo.GetAsync(id, ct);
            if (account is null) return Results.NotFound();
            if (account.Kind != WhatsAppObserver.SourceKey)
            {
                return Results.BadRequest(new { error = "account_not_whatsapp" });
            }
            try
            {
                var creds = WhatsAppCredentials.Parse(account.CredentialsJson);
                if (!await sessions.IsOwnedAsync(creds.SessionId, ct)) return Results.NotFound();
                return Results.Ok(await client.ListChatsAsync(creds.SessionId, ct));
            }
            catch (Exception ex)
            {
                return SidecarError(logger, ex);
            }
        });

        // Sidecar-Session beenden (Logout + Auth-State löschen). Vom UI beim Account-Löschen.
        group.MapDelete("/whatsapp/session/{sessionId}", async (
            string sessionId,
            IWhatsAppSidecarClient client,
            WhatsAppSessionRepository sessions,
            ILogger<WhatsAppSessionRepository> logger,
            CancellationToken ct) =>
        {
            // Fremde/unbekannte Session: wie "schon weg" behandeln, aber nichts anfassen.
            if (!await sessions.IsOwnedAsync(sessionId, ct)) return Results.NoContent();
            try
            {
                await client.DeleteSessionAsync(sessionId, ct);
                await sessions.ReleaseAsync(sessionId, ct);
                return Results.NoContent();
            }
            catch (Exception ex)
            {
                return SidecarError(logger, ex);
            }
        });

        return app;
    }

    private static IResult SidecarError(ILogger? logger = null, Exception? ex = null)
    {
        if (logger is not null && ex is not null)
        {
            logger.LogWarning(ex, "WhatsApp-Sidecar-Aufruf fehlgeschlagen.");
        }
        return Results.BadRequest(new
        {
            error = "sidecar_unreachable",
            detail = "WhatsApp-Dienst nicht erreichbar oder Anfrage fehlgeschlagen.",
        });
    }

    /// <summary>Eine Microsoft-Anmeldung entsteht nur über die Anmeldung selbst, nie aus dem Browser.</summary>
    private static void RequirePassword(ImapCredentials creds)
    {
        if (creds.Microsoft is not null) throw new ArgumentException("Bitte „Mit Microsoft anmelden“ nehmen.");
    }

    private static async Task<IResult> ListImapFoldersAsync(
        Func<Task<string>> credentialsJsonProvider,
        ImapClient client,
        ILogger logger,
        CancellationToken ct)
    {
        try
        {
            var credentialsJson = await credentialsJsonProvider();
            var creds = ImapCredentials.Parse(credentialsJson);
            var folders = await client.ListFoldersAsync(creds, ct);
            return Results.Ok(folders);
        }
        catch (ArgumentException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
        catch (JsonException)
        {
            return Results.BadRequest(new { error = "credentials_invalid" });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "IMAP-Folder-Listing fehlgeschlagen.");
            return Results.BadRequest(new { error = "imap_request_failed", detail = SafeError.Describe(ex) });
        }
    }

    private static SourceAccountDto ToDto(SourceAccount a)
    {
        var credentialsRedacted = RedactCredentials(a.Kind, a.CredentialsJson);
        return new SourceAccountDto(
            a.Id,
            a.Kind,
            a.DisplayName,
            credentialsRedacted,
            a.Allowlist,
            a.Enabled,
            a.CreatedAt,
            a.UpdatedAt,
            a.AllDirectChats,
            a.Blocklist);
    }

    private static Dictionary<string, string?> RedactCredentials(string kind, string credentialsJson)
    {
        // Für Sichtbarkeit im UI ohne Geheimnisse: nur unkritische Felder durchlassen.
        var result = new Dictionary<string, string?>();
        try
        {
            using var doc = JsonDocument.Parse(credentialsJson);
            if (kind == ImapObserver.SourceKey)
            {
                if (doc.RootElement.TryGetProperty("imapHost", out var ih))
                    result["imapHost"] = ih.GetString();
                if (doc.RootElement.TryGetProperty("smtpHost", out var sh))
                    result["smtpHost"] = sh.GetString();
                if (doc.RootElement.TryGetProperty("username", out var un))
                    result["username"] = un.GetString();
                result["password"] = "***";
                if (doc.RootElement.TryGetProperty("microsoft", out var ms) && ms.ValueKind == JsonValueKind.Object)
                    result["login"] = "microsoft";
            }
            else if (kind == WhatsAppObserver.SourceKey)
            {
                // Keine Geheimnisse in den Credentials — Auth-State liegt im Sidecar.
                if (doc.RootElement.TryGetProperty("sessionId", out var sid))
                    result["sessionId"] = sid.GetString();
                if (doc.RootElement.TryGetProperty("phoneLabel", out var pl))
                    result["phoneLabel"] = pl.GetString();
            }
        }
        catch (JsonException)
        {
            // Defekte Credentials → leeres Mapping. UI zeigt Account trotzdem an.
        }
        return result;
    }

    private sealed record CreateAccountPayload(
        string Kind,
        string DisplayName,
        Dictionary<string, object> Credentials,
        IReadOnlyList<string>? Allowlist,
        bool? AllDirectChats = null,
        IReadOnlyList<string>? Blocklist = null);

    private sealed record UpdateAccountPayload(
        string? DisplayName,
        Dictionary<string, object>? Credentials,
        IReadOnlyList<string>? Allowlist,
        bool? Enabled,
        bool? AllDirectChats = null,
        IReadOnlyList<string>? Blocklist = null);

    private sealed record ListImapFoldersPayload(Dictionary<string, object> Credentials);
    private sealed record StartWhatsAppPayload(string? SessionId);
    private sealed record ResolveChatPayload(string? Phone);
    private sealed record PairingCodePayload(string? Phone);

    private sealed record SourceAccountDto(
        long Id,
        string Kind,
        string DisplayName,
        Dictionary<string, string?> Credentials,
        IReadOnlyList<string> Allowlist,
        bool Enabled,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt,
        bool AllDirectChats,
        IReadOnlyList<string> Blocklist);
}
