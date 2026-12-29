using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Llm;
using NauAssist.Backend.Features.Infrastructure.Security;
using NauAssist.Backend.Features.Mail;
using NauAssist.Backend.Features.Mail.Client;
using NauAssist.Backend.Features.Mail.Newsletters;
using NauAssist.Backend.Features.Mail.Rules;

namespace NauAssist.Backend.Endpoints;

/// <summary>
/// REST-Schnittstelle des Mail-Clients. Alle Aufrufe laufen über die Postfächer des angemeldeten
/// Nutzers; schreibende Aufrufe nehmen nur JSON (kein multipart), damit fremde Seiten sie nicht per
/// einfachem Formular auslösen können.
/// </summary>
public static partial class MailEndpoints
{
    public const string ImageClientName = "MailImages";

    private const int PageSize = 40;
    private const int MaxImageBytes = 8_000_000;
    private const long MaxAttachmentBytes = 18_000_000;

    /// <summary>Vorlauf für "Rückgängig" beim sofortigen Senden.</summary>
    private static readonly TimeSpan UndoWindow = TimeSpan.FromSeconds(7);

    private static readonly string[] Palette = ["#60a5fa", "#34d399", "#f472b6", "#fb923c", "#a78bfa", "#2dd4bf", "#f87171"];

    public static IEndpointRouteBuilder MapMailEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/mail");
        group.AddEndpointFilter(HandleErrors);

        MapReading(group);
        MapActions(group);
        MapNewsletters(group);
        MapDrafts(group);
        MapAi(group);
        return app;
    }

    private static void MapReading(RouteGroupBuilder group)
    {
        group.MapGet("/accounts", async (SourceAccountRepository accounts, CancellationToken ct) =>
        {
            var list = await accounts.ListAsync(ImapObserver.SourceKey, ct);
            return Results.Ok(list.Select((a, i) => new AccountDto(
                a.Id, a.DisplayName, Address(a), a.Color ?? Palette[i % Palette.Length], a.Enabled)));
        });

        group.MapPut("/accounts/{id:long}", async (
            long id, AccountPayload body, SourceAccountRepository accounts, Func<DateTimeOffset> clock, CancellationToken ct) =>
        {
            if (await FindAccountAsync(accounts, id, ct) is null) return Results.NotFound();
            if (body.Color is not null)
            {
                if (!ColorRegex().IsMatch(body.Color)) return Results.BadRequest(new { error = "Ungültige Farbe." });
                await accounts.SetColorAsync(id, body.Color.ToLowerInvariant(), clock(), ct);
            }
            if (!string.IsNullOrWhiteSpace(body.Name))
            {
                await accounts.UpdateAsync(id, body.Name.Trim(), null, null, null, clock(), ct);
            }
            return Results.NoContent();
        });

        // Ordner aller aktiven Postfächer. Ein gestörtes Postfach blockiert die anderen nicht.
        group.MapGet("/folders", async (
            SourceAccountRepository accounts, IMailClientGateway gateway, ILoggerFactory logs, CancellationToken ct) =>
        {
            var list = await accounts.ListEnabledAsync(ImapObserver.SourceKey, ct);
            var result = await Task.WhenAll(list.Select(async a =>
            {
                try
                {
                    var folders = await gateway.FoldersAsync(a, ct);
                    return new AccountFoldersDto(a.Id, folders, null);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    logs.CreateLogger("MailEndpoints").LogWarning(ex, "Ordner von Postfach {Id} nicht abrufbar.", a.Id);
                    return new AccountFoldersDto(a.Id, [], SafeError.Describe(ex));
                }
            }));
            return Results.Ok(result);
        });

        // Vom Mailserver für Plus-Adressen angelegte Ordner. Getrennt von /folders, weil dafür jeder Ordner geöffnet wird.
        group.MapGet("/folders/plus", async (
            SourceAccountRepository accounts, IMailClientGateway gateway, IMemoryCache cache, ILoggerFactory logs, CancellationToken ct) =>
        {
            var list = await accounts.ListEnabledAsync(ImapObserver.SourceKey, ct);
            var result = await Task.WhenAll(list.Select(async a =>
            {
                // Eine gefundene Adresse gilt weiter, auch wenn der Ordner leer wird; ohne Treffer erst bei neuem Inhalt wieder nachsehen.
                string Found(MailFolderInfo f) => $"mail-plus:{a.Id}:{f.Path}";
                string Missed(MailFolderInfo f) => $"mail-plus:{a.Id}:{f.Path}:{f.Total}";
                try
                {
                    var own = (await gateway.FoldersAsync(a, ct)).Where(f => f.Kind is null).ToList();
                    var open = own.Where(f => f.Total > 0 && !cache.TryGetValue(Found(f), out _) && !cache.TryGetValue(Missed(f), out _)).ToList();
                    if (open.Count > 0)
                    {
                        var hits = await gateway.PlusFoldersAsync(a, open, ct);
                        foreach (var f in open)
                        {
                            if (hits.TryGetValue(f.Path, out var address)) cache.Set(Found(f), address, TimeSpan.FromDays(7));
                            else cache.Set(Missed(f), true, TimeSpan.FromDays(1));
                        }
                    }
                    var addresses = own.Select(f => (f.Path, Address: cache.Get<string>(Found(f))))
                        .Where(x => x.Address is not null).ToDictionary(x => x.Path, x => x.Address!);
                    return new PlusFoldersDto(a.Id, addresses);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    logs.CreateLogger("MailEndpoints").LogWarning(ex, "Plus-Adressen von Postfach {Id} nicht abrufbar.", a.Id);
                    return new PlusFoldersDto(a.Id, null);
                }
            }));
            return Results.Ok(result);
        });

        // Liste eines Ordners; ohne accountId die gemeinsame Ansicht aller aktiven Postfächer.
        group.MapGet("/messages", async (
            long? accountId, string? folder, string? q, string? filter, string? cursor,
            SourceAccountRepository accounts, IMailClientGateway gateway, MailRepository mirror,
            ILoggerFactory logs, CancellationToken ct) =>
        {
            var all = await accounts.ListEnabledAsync(ImapObserver.SourceKey, ct);
            var chosen = accountId is null ? all : all.Where(a => a.Id == accountId).ToList();
            if (accountId is not null && chosen.Count == 0) return Results.NotFound();

            var name = string.IsNullOrWhiteSpace(folder) ? MailFolders.Inbox : folder;
            var query = new MailListQuery(
                string.IsNullOrWhiteSpace(q) ? null : q.Trim()[..Math.Min(q.Trim().Length, 200)],
                filter == "unread", filter == "flagged");
            var positions = ParseCursor(cursor);

            var pages = await Task.WhenAll(chosen
                .Where(a => cursor is null || positions.ContainsKey(a.Id))
                .Select(async a =>
                {
                    try
                    {
                        var page = await gateway.ListAsync(
                            a, name, query, positions.TryGetValue(a.Id, out var before) ? before : null, PageSize, ct);
                        return (Account: a, Page: page, Error: (string?)null);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        logs.CreateLogger("MailEndpoints").LogWarning(ex, "Postfach {Id} nicht abrufbar.", a.Id);
                        return (Account: a, Page: new MailPage([], false), Error: SafeError.Describe(ex));
                    }
                }));

            // Aus den (je Postfach absteigenden) Listen immer die neueste Mail nehmen, bis die Seite voll ist.
            var items = new List<MessageDto>();
            var taken = pages.ToDictionary(p => p.Account.Id, _ => 0);
            var triage = await mirror.ListTriageAsync(ct);
            while (items.Count < PageSize)
            {
                var next = pages.Where(p => taken[p.Account.Id] < p.Page.Items.Count)
                    .OrderByDescending(p => p.Page.Items[taken[p.Account.Id]].ReceivedAt)
                    .FirstOrDefault();
                if (next.Account is null) break;
                var entry = next.Page.Items[taken[next.Account.Id]++];
                items.Add(ToDto(next.Account.Id, entry, triage));
            }

            var rest = pages
                .Where(p => taken[p.Account.Id] < p.Page.Items.Count || p.Page.HasMore)
                .Select(p => taken[p.Account.Id] == 0
                    ? $"{p.Account.Id}:{(positions.TryGetValue(p.Account.Id, out var same) ? same : uint.MaxValue)}"
                    : $"{p.Account.Id}:{p.Page.Items[taken[p.Account.Id] - 1].Uid}");
            var nextCursor = string.Join(',', rest);
            return Results.Ok(new MessagesDto(
                items,
                nextCursor.Length == 0 ? null : nextCursor,
                pages.Where(p => p.Error is not null).Select(p => new AccountErrorDto(p.Account.Id, p.Error!)).ToList()));
        });

        // Mails, auf die der Nutzer laut Einstufung noch antworten sollte.
        group.MapGet("/waiting", async (
            MailRepository mirror, CancellationToken ct) =>
        {
            var open = await mirror.ListUnansweredAsync(importantOnly: false, ct);
            return Results.Ok(open.OrderByDescending(m => m.ReceivedAt).Take(60).Select(m => new MessageDto(
                m.AccountId, m.Folder, m.UidValidity, m.Uid, m.MessageId, m.FromAddress, m.FromName, m.ToAddresses,
                m.Subject, m.Snippet, m.ReceivedAt, m.Seen, false, m.Answered, false,
                m.Importance?.ToWire(), true, m.TriageReason)));
        });

        group.MapGet("/message", async (
            long accountId, string folder, uint uid,
            SourceAccountRepository accounts, IMailClientGateway gateway, MailRepository mirror, CancellationToken ct) =>
        {
            if (await FindAccountAsync(accounts, accountId, ct) is not { } account) return Results.NotFound();
            var mail = await gateway.OpenAsync(account, folder, uid, ct);
            if (mail is null) return Results.NotFound(new { error = "Diese Mail gibt es hier nicht mehr." });
            return Results.Ok(new FullMessageDto(
                ToDto(accountId, mail.Entry, await mirror.ListTriageAsync(ct)),
                mail.To, mail.Cc, mail.ReplyTo, mail.References, mail.Text, mail.Html, mail.Attachments,
                mail.Unsubscribe is { Method: not UnsubscribeMethods.None } u ? new UnsubscribeDto(u.Method, u.Page?.AbsoluteUri, u.Suspicious) : null));
        });

        // Sprung zu einer Mail, von der nur die Message-ID bekannt ist (z.B. aus einem Terminvorschlag).
        group.MapGet("/locate", async (
            string messageId, SourceAccountRepository accounts, IMailClientGateway gateway, MailRepository mirror,
            CancellationToken ct) =>
        {
            var id = ImapMailGateway.NormalizeId(messageId);
            if (id is null) return Results.NotFound();
            var known = (await mirror.ListAllAsync(ct)).FirstOrDefault(m => m.MessageId == id && m.Direction == MailDirection.In);
            foreach (var account in (await accounts.ListEnabledAsync(ImapObserver.SourceKey, ct))
                         .OrderByDescending(a => a.Id == known?.AccountId))
            {
                foreach (var folder in new[] { MailFolders.Inbox, MailFolders.Archive })
                {
                    if (await gateway.FindAsync(account, folder, id, ct) is { } uid)
                    {
                        return Results.Ok(new { accountId = account.Id, folder, uid });
                    }
                }
            }
            return Results.NotFound(new { error = "Die Mail wurde nicht gefunden." });
        });

        group.MapGet("/attachment", async (
            long accountId, string folder, uint uid, string part,
            SourceAccountRepository accounts, IMailClientGateway gateway, HttpContext ctx, CancellationToken ct) =>
        {
            if (await FindAccountAsync(accounts, accountId, ct) is not { } account) return Results.NotFound();
            var file = await gateway.AttachmentAsync(account, folder, uid, part, ct);
            if (file is null) return Results.NotFound();
            // Immer als Download und nie mit fremdem Typ: ein HTML-Anhang darf nicht in unserer Origin laufen.
            ctx.Response.Headers.CacheControl = "private, no-store";
            return Results.File(file.Data, "application/octet-stream", file.FileName);
        });

        // Externe Bilder einer Mail, erst nach Klick auf "Bilder anzeigen". Der Absender sieht den Server, nicht den Nutzer.
        group.MapGet("/image", async (string url, IHttpClientFactory http, HttpContext ctx, CancellationToken ct) =>
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            {
                return Results.BadRequest();
            }
            try
            {
                using var response = await http.CreateClient(ImageClientName)
                    .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
                var type = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
                if (!response.IsSuccessStatusCode
                    || type is not ("image/png" or "image/jpeg" or "image/jpg" or "image/gif" or "image/webp" or "image/avif")
                    || response.Content.Headers.ContentLength > MaxImageBytes)
                {
                    return Results.NotFound();
                }
                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                using var buffer = new MemoryStream();
                var chunk = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(chunk, ct)) > 0)
                {
                    if (buffer.Length + read > MaxImageBytes) return Results.NotFound();
                    buffer.Write(chunk, 0, read);
                }
                ctx.Response.Headers.CacheControl = "private, max-age=86400";
                return Results.File(buffer.ToArray(), type);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return Results.NotFound();
            }
        });
    }

    private static void MapActions(RouteGroupBuilder group)
    {
        group.MapPost("/flags", async (
            FlagsPayload body, SourceAccountRepository accounts, IMailClientGateway gateway, MailRepository mirror,
            CancellationToken ct) =>
        {
            if (body.Uids is not { Length: > 0 and <= 500 }) return Results.BadRequest(new { error = "Keine Mail ausgewählt." });
            if (await FindAccountAsync(accounts, body.AccountId, ct) is not { } account) return Results.NotFound();
            await gateway.SetFlagsAsync(account, body.Folder, body.Uids, body.UidValidity, body.Seen, body.Flagged, null, ct);
            if (body.Seen is { } seen) await mirror.SetSeenAsync(account.Id, body.Folder, body.Uids, seen, ct);
            return Results.NoContent();
        });

        group.MapPost("/move", async (
            MovePayload body, SourceAccountRepository accounts, IMailClientGateway gateway, MailRepository mirror,
            CancellationToken ct) =>
        {
            if (body.Uids is not { Length: > 0 and <= 500 }) return Results.BadRequest(new { error = "Keine Mail ausgewählt." });
            if (string.IsNullOrWhiteSpace(body.Target)) return Results.BadRequest(new { error = "Zielordner fehlt." });
            if (await FindAccountAsync(accounts, body.AccountId, ct) is not { } account) return Results.NotFound();
            var moved = await gateway.MoveAsync(account, body.Folder, body.Uids, body.UidValidity, body.Target, ct);
            foreach (var uid in body.Uids) await mirror.RemoveAsync(account.Id, body.Folder, uid, ct);
            return Results.Ok(moved);
        });

        group.MapPost("/folders", async (
            FolderPayload body, SourceAccountRepository accounts, IMailClientGateway gateway, CancellationToken ct) =>
        {
            var name = FolderName(body.Name);
            if (await FindAccountAsync(accounts, body.AccountId, ct) is not { } account) return Results.NotFound();
            return Results.Ok(await gateway.CreateFolderAsync(account, name, ct));
        });

        // Umbenennen: Regeln, die in den Ordner (oder darunter) sortieren, ziehen mit.
        group.MapPost("/folders/rename", async (
            FolderPayload body, SourceAccountRepository accounts, IMailClientGateway gateway, MailRuleRepository rules,
            IMemoryCache cache, Func<DateTimeOffset> clock, CancellationToken ct) =>
        {
            var name = FolderName(body.Name);
            if (string.IsNullOrWhiteSpace(body.Path)) return Results.BadRequest(new { error = "Ordner fehlt." });
            if (await FindAccountAsync(accounts, body.AccountId, ct) is not { } account) return Results.NotFound();

            var affected = await RulesIntoAsync(rules, account.Id, body.Path, ct);
            if (affected.FirstOrDefault(r => r.AccountId is null) is { } shared
                && (await accounts.ListAsync(ImapObserver.SourceKey, ct)).Count > 1)
            {
                return Results.BadRequest(new { error = $"Die Regel „{shared.Name}“ sortiert Mails aller Postfächer hierher. Bitte zuerst die Regel ändern." });
            }

            var renamed = await gateway.RenameFolderAsync(account, body.Path, name, ct);
            foreach (var rule in affected)
            {
                var target = renamed.Path + rule.Actions.MoveToFolder!.Trim()[body.Path.Length..];
                await rules.UpdateAsync(
                    rule.Id, new MailRulePatch(null, null, false, null, null, null, rule.Actions with { MoveToFolder = target }),
                    clock(), CancellationToken.None, MailRuleEditor.User);
            }
            cache.Remove($"mail-plus:{account.Id}:{body.Path}");
            return Results.Ok(renamed);
        });

        // Löschen: Die Mails landen im Papierkorb. Regeln würden den Ordner sonst sofort wieder anlegen.
        group.MapPost("/folders/delete", async (
            FolderPayload body, SourceAccountRepository accounts, IMailClientGateway gateway, MailRuleRepository rules,
            IMemoryCache cache, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Path)) return Results.BadRequest(new { error = "Ordner fehlt." });
            if (await FindAccountAsync(accounts, body.AccountId, ct) is not { } account) return Results.NotFound();
            if ((await RulesIntoAsync(rules, account.Id, body.Path, ct)).FirstOrDefault() is { } rule)
            {
                return Results.BadRequest(new { error = $"Die Regel „{rule.Name}“ sortiert Mails hierher. Bitte zuerst die Regel ändern oder löschen." });
            }
            await gateway.DeleteFolderAsync(account, body.Path, ct);
            cache.Remove($"mail-plus:{account.Id}:{body.Path}");
            return Results.NoContent();
        });

        group.MapPost("/waiting/dismiss", async (
            MessageRefPayload body, MailRepository mirror, Func<DateTimeOffset> clock, CancellationToken ct) =>
            await mirror.DismissAsync(body.AccountId, body.Folder, body.Uid, clock(), ct) ? Results.NoContent() : Results.NotFound());
    }

    /// <summary>Newsletter abbestellen. Hinter jedem Aufruf steht ein Klick des Nutzers; der Agent erreicht diese Endpunkte nicht.</summary>
    private static void MapNewsletters(RouteGroupBuilder group)
    {
        group.MapGet("/unsubscribed", async (UnsubscribedSenders senders, CancellationToken ct) =>
            Results.Ok((await senders.ListAsync(ct)).Select(s => new
            {
                s.AccountId, s.Address, s.Method, s.At, IgnoredFrom = s.At + UnsubscribedSender.Grace,
            })));

        group.MapPost("/unsubscribe", async (
            UnsubscribePayload body, SourceAccountRepository accounts, NewsletterService newsletters, CancellationToken ct) =>
            await FindAccountAsync(accounts, body.AccountId, ct) is { } account
                ? Results.Ok(await newsletters.UnsubscribeAsync(account, body.Folder, body.Uid, body.UidValidity, body.DespiteWarning, ct))
                : Results.NotFound());

        group.MapPost("/newsletters/old", async (
            OldMailsPayload body, SourceAccountRepository accounts, NewsletterService newsletters, CancellationToken ct) =>
            await FindAccountAsync(accounts, body.AccountId, ct) is { } account
                ? Results.Ok(new { Count = (await newsletters.OldMailsAsync(account, Senders(body), ct)).Count })
                : Results.NotFound());

        group.MapPost("/newsletters/trash", async (
            OldMailsPayload body, SourceAccountRepository accounts, NewsletterService newsletters, CancellationToken ct) =>
            await FindAccountAsync(accounts, body.AccountId, ct) is { } account
                ? Results.Ok(await newsletters.TrashAsync(account, Senders(body), ct))
                : Results.NotFound());

        // Ohne Absender ginge es um alle Newsletter.
        static string[] Senders(OldMailsPayload body) =>
            body.Addresses is { Length: > 0 and <= 50 } && body.Addresses.All(MailComposer.IsAddress)
                ? body.Addresses
                : throw new ArgumentException("Absender fehlt.");
    }

    private static void MapDrafts(RouteGroupBuilder group)
    {
        group.MapGet("/drafts", async (MailDraftRepository drafts, CancellationToken ct) =>
            Results.Ok((await drafts.ListAsync(ct)).Select(ToDraftDto)));

        group.MapPost("/drafts", async (
            DraftPayload body, MailDraftRepository drafts, SourceAccountRepository accounts, Func<DateTimeOffset> clock,
            CancellationToken ct) =>
        {
            if (await FindAccountAsync(accounts, body.Content.AccountId, ct) is null) return Results.NotFound();
            // Anhänge bleiben bis zum Senden im Browser — das Autospeichern soll sie nicht dauernd hochladen.
            // Schon hochgeladene (zurückgeholter Versand) bleiben dabei erhalten.
            var content = Normalize(body.Content) with { Attachments = await StoredAttachmentsAsync(drafts, body.Id, ct) };
            var saved = await drafts.SaveAsync(body.Id, content, null, clock(), ct);
            return saved is null ? Results.Conflict(new { error = "Diese Mail wird schon verschickt." }) : Results.Ok(ToDraftDto(saved));
        });

        group.MapDelete("/drafts/{id:long}", async (long id, MailDraftRepository drafts, CancellationToken ct) =>
            await drafts.DeleteAsync(id, sent: false, ct) ? Results.NoContent() : Results.NotFound());

        // Senden: legt die Mail in den Postausgang. Ohne sendAt geht sie nach dem Rückgängig-Fenster raus.
        group.MapPost("/send", async (
            SendPayload body, MailDraftRepository drafts, SourceAccountRepository accounts, MailOutbox outbox,
            Func<DateTimeOffset> clock, CancellationToken ct) =>
        {
            if (await FindAccountAsync(accounts, body.Content.AccountId, ct) is not { Enabled: true }) return Results.NotFound();
            var content = Normalize(body.Content);
            if (body.KeepAttachments && await StoredAttachmentsAsync(drafts, body.Id, ct) is { } stored)
            {
                content = content with { Attachments = [.. stored, .. content.Attachments ?? []] };
            }
            if (Validate(content) is { } error) return Results.BadRequest(new { error });

            var now = clock();
            var sendAt = body.SendAt is { } at && at > now + UndoWindow ? at : now + UndoWindow;
            if (sendAt > now.AddYears(1)) return Results.BadRequest(new { error = "Der Zeitpunkt liegt zu weit in der Zukunft." });
            var saved = await drafts.SaveAsync(body.Id, content, sendAt, now, ct);
            if (saved is null) return Results.Conflict(new { error = "Diese Mail wird schon verschickt." });
            outbox.Wake();
            return Results.Ok(ToDraftDto(saved));
        });

        // "Rückgängig" bzw. geplanten Versand zurückholen.
        group.MapPost("/drafts/{id:long}/unschedule", async (
            long id, MailDraftRepository drafts, Func<DateTimeOffset> clock, CancellationToken ct) =>
        {
            if (!await drafts.UnscheduleAsync(id, clock(), ct))
            {
                return Results.Conflict(new { error = "Zu spät — die Mail ist schon unterwegs." });
            }
            return Results.Ok(ToDraftDto((await drafts.GetAsync(id, ct))!));
        });
    }

    private static void MapAi(RouteGroupBuilder group)
    {
        var ai = group.MapGroup("/ai").RequireRateLimiting(ChatEndpoints.LlmRateLimitPolicy);

        ai.MapPost("/replies", async (
            RepliesPayload body, SourceAccountRepository accounts, IMailClientGateway gateway, MailAiWriter writer,
            IMemoryCache cache, IUserContext user, CancellationToken ct) =>
        {
            if (await FindAccountAsync(accounts, body.AccountId, ct) is not { } account) return Results.NotFound();
            var key = $"mail-replies:{user.UserId}:{body.AccountId}:{body.Folder}:{body.Uid}";
            if (!body.Fresh && cache.TryGetValue(key, out IReadOnlyList<MailReplyOption>? cached)) return Results.Ok(new { options = cached });

            var mail = await gateway.OpenAsync(account, body.Folder, body.Uid, ct);
            if (mail is null) return Results.NotFound(new { error = "Diese Mail gibt es hier nicht mehr." });
            var options = await writer.SuggestRepliesAsync(mail, SenderName(account), ct);
            if (options.Count > 0) cache.Set(key, options, TimeSpan.FromHours(6));
            return Results.Ok(new { options });
        });

        ai.MapPost("/write", async (
            WritePayload body, SourceAccountRepository accounts, IMailClientGateway gateway, MailAiWriter writer,
            MailAddressBook people, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Instruction) || body.Instruction.Length > 2_000)
            {
                return Results.BadRequest(new { error = "Bitte sage kurz, was geschrieben werden soll." });
            }
            if (await FindAccountAsync(accounts, body.AccountId, ct) is not { } account) return Results.NotFound();
            var mail = body is { RefFolder: { } folder, RefUid: { } uid } ? await gateway.OpenAsync(account, folder, uid, ct) : null;
            var result = await writer.WriteAsync(body.Instruction, body.Text, body.To, mail, SenderName(account), ct);
            if (result is null)
            {
                return Results.Json(new { error = "Das Modell hat keinen brauchbaren Text geliefert." }, statusCode: 502);
            }
            var recipient = await people.FindAsync(result.Recipient, body.Instruction, account.Id, ct);
            return Results.Ok(new { result.Subject, result.Text, recipient });
        });
    }

    /// <summary>Mail-Server-Fehler als verständliche Meldung statt 500.</summary>
    internal static async ValueTask<object?> HandleErrors(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (Exception ex) when (ex is MailPolicyException or ArgumentException)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
        catch (Exception ex) when (ex is MailKit.ProtocolException or MailKit.CommandException or MailKit.ServiceNotConnectedException
                                       or MailKit.Security.AuthenticationException or MailKit.Security.SslHandshakeException
                                       or IOException or System.Net.Sockets.SocketException or TimeoutException or HttpRequestException
                                   && !context.HttpContext.RequestAborted.IsCancellationRequested)
        {
            if (ex is LlmNotConfiguredException) throw;
            context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("MailEndpoints").LogWarning(ex, "Mail-Anfrage fehlgeschlagen.");
            return Results.Json(new { error = SafeError.Describe(ex) }, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    internal static async Task<SourceAccount?> FindAccountAsync(SourceAccountRepository accounts, long id, CancellationToken ct) =>
        await accounts.GetAsync(id, ct) is { Kind: ImapObserver.SourceKey } a ? a : null;

    private static string FolderName(string? raw)
    {
        var name = raw?.Trim();
        return string.IsNullOrWhiteSpace(name) || name.Length > 100 || name.Any(char.IsControl)
            ? throw new ArgumentException("Ungültiger Ordnername.")
            : name;
    }

    /// <summary>Regeln, die in diesem Postfach in den Ordner oder einen seiner Unterordner verschieben.</summary>
    private static async Task<List<MailRule>> RulesIntoAsync(MailRuleRepository rules, long accountId, string path, CancellationToken ct) =>
        (await rules.ListAsync(ct))
        .Where(r => r.AccountId is null || r.AccountId == accountId)
        .Where(r => r.Actions.MoveToFolder?.Trim() is { } target
                    && target.StartsWith(path, StringComparison.OrdinalIgnoreCase)
                    && (target.Length == path.Length || target[path.Length] is '/' or '.'))
        .ToList();

    private static string Address(SourceAccount a)
    {
        try
        {
            return ImapCredentials.Parse(a.CredentialsJson).EffectiveFromAddress;
        }
        catch (ArgumentException)
        {
            return ""; // Zugangsdaten nicht lesbar (z.B. Schlüsselring verloren).
        }
    }

    private static string? SenderName(SourceAccount a) => ImapCredentials.Parse(a.CredentialsJson).FromName;

    private static async Task<IReadOnlyList<MailDraftAttachment>?> StoredAttachmentsAsync(
        MailDraftRepository drafts, long? id, CancellationToken ct) =>
        id is { } known ? (await drafts.GetAsync(known, ct))?.Content.Attachments : null;

    private static MailDraftContent Normalize(MailDraftContent c) => c with
    {
        To = c.To ?? "",
        Cc = c.Cc ?? "",
        Bcc = c.Bcc ?? "",
        Subject = c.Subject ?? "",
        BodyHtml = MailHtml.SanitizeOutgoing(c.BodyHtml ?? ""),
        Mode = c.Mode is MailDraftModes.Reply or MailDraftModes.Forward ? c.Mode : MailDraftModes.New,
        RefMessageId = ImapMailGateway.NormalizeId(c.RefMessageId),
    };

    private static string? Validate(MailDraftContent c)
    {
        var count = 0;
        foreach (var value in new[] { c.To, c.Cc, c.Bcc })
        {
            if (!MailComposer.TryParseList(value, out var list)) return $"Ungültige Adresse: {value}";
            count += list.Count;
        }
        if (count == 0) return "Bitte mindestens einen Empfänger angeben.";
        if (count > 100) return "Höchstens 100 Empfänger pro Mail.";
        if ((c.Attachments ?? []).Sum(a => a.Base64.Length * 3L / 4) > MaxAttachmentBytes) return "Die Anhänge sind zusammen größer als 18 MB.";
        return null;
    }

    private static Dictionary<long, uint> ParseCursor(string? cursor)
    {
        var result = new Dictionary<long, uint>();
        foreach (var part in (cursor ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split(':');
            if (pair.Length == 2 && long.TryParse(pair[0], out var id) && uint.TryParse(pair[1], out var uid)) result[id] = uid;
        }
        return result;
    }

    private static MessageDto ToDto(long accountId, MailListEntry e, IReadOnlyDictionary<(long, string), MailTriageInfo> triage)
    {
        var info = e.MessageId is not null && triage.TryGetValue((accountId, e.MessageId), out var t) ? t : null;
        return new MessageDto(
            accountId, e.Folder, e.UidValidity, e.Uid, e.MessageId, e.FromAddress, e.FromName, e.ToAddresses, e.Subject,
            e.Snippet, e.ReceivedAt, e.Seen, e.Flagged, e.Answered, e.HasAttachments,
            info?.Importance, info is { NeedsReply: true } && !e.Answered, info?.Reason);
    }

    private static DraftDto ToDraftDto(MailDraft d) => new(
        d.Id, d.Status, d.Content with { Attachments = null },
        (d.Content.Attachments ?? []).Select(a => a.FileName).ToList(),
        MailHtml.ToText(d.Content.BodyHtml), d.SendAt, d.Error, d.UpdatedAt);

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex ColorRegex();

    private sealed record AccountDto(long Id, string Name, string Address, string Color, bool Enabled);
    private sealed record AccountPayload(string? Name, string? Color);
    private sealed record AccountFoldersDto(long AccountId, IReadOnlyList<MailFolderInfo> Folders, string? Error);
    private sealed record AccountErrorDto(long AccountId, string Error);
    private sealed record MessageDto(
        long AccountId, string Folder, uint UidValidity, uint Uid, string? MessageId, string FromAddress, string FromName,
        string ToAddresses, string Subject, string Snippet, DateTimeOffset ReceivedAt, bool Seen, bool Flagged,
        bool Answered, bool HasAttachments, string? Importance, bool NeedsReply, string? Reason);
    private sealed record MessagesDto(IReadOnlyList<MessageDto> Items, string? NextCursor, IReadOnlyList<AccountErrorDto> Errors);
    private sealed record FullMessageDto(
        MessageDto Message, IReadOnlyList<MailPerson> To, IReadOnlyList<MailPerson> Cc, IReadOnlyList<MailPerson> ReplyTo,
        IReadOnlyList<string> References, string Text, string? Html, IReadOnlyList<MailAttachmentInfo> Attachments,
        UnsubscribeDto? Unsubscribe);
    /// <param name="Url">Seite zum Abbestellen im Browser, falls es eine gibt.</param>
    private sealed record UnsubscribeDto(string Method, string? Url, bool Suspicious);
    private sealed record UnsubscribePayload(long AccountId, string Folder, uint Uid, uint UidValidity, bool DespiteWarning = false);
    private sealed record OldMailsPayload(long AccountId, string[] Addresses);
    private sealed record FlagsPayload(long AccountId, string Folder, uint[] Uids, uint? UidValidity, bool? Seen, bool? Flagged);
    private sealed record MovePayload(long AccountId, string Folder, uint[] Uids, uint? UidValidity, string Target);
    private sealed record FolderPayload(long AccountId, string? Name, string? Path = null);
    private sealed record PlusFoldersDto(long AccountId, IReadOnlyDictionary<string, string>? Addresses);
    private sealed record MessageRefPayload(long AccountId, string Folder, uint Uid);
    private sealed record RepliesPayload(long AccountId, string Folder, uint Uid, bool Fresh = false);
    private sealed record WritePayload(long AccountId, string Instruction, string? Text, string? To, string? RefFolder, uint? RefUid);
    private sealed record DraftPayload(long? Id, MailDraftContent Content);
    private sealed record SendPayload(long? Id, MailDraftContent Content, DateTimeOffset? SendAt, bool KeepAttachments = false);
    private sealed record DraftDto(
        long Id, string Status, MailDraftContent Content, IReadOnlyList<string> AttachmentNames, string Text,
        DateTimeOffset? SendAt, string? Error, DateTimeOffset UpdatedAt);
}
