using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;
using NauAssist.Backend.Features.Events;
using NauAssist.Backend.Features.Infrastructure.Auth;
using NauAssist.Backend.Features.Infrastructure.Persistence;
using NauAssist.Backend.Features.Infrastructure.Security;

namespace NauAssist.Backend.Features.Mail.Client;

/// <summary>Verschickt einen beanspruchten Entwurf: SMTP, Kopie in "Gesendet", Antwort-Markierung.</summary>
public sealed class MailDispatcher
{
    private readonly MailDraftRepository _drafts;
    private readonly SourceAccountRepository _accounts;
    private readonly IMailClientGateway _gateway;
    private readonly IMailSender _sender;
    private readonly MailRepository _mirror;
    private readonly ProactiveEventBroker _broker;
    private readonly IUserContext _user;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ILogger<MailDispatcher> _logger;

    public MailDispatcher(
        MailDraftRepository drafts,
        SourceAccountRepository accounts,
        IMailClientGateway gateway,
        IMailSender sender,
        MailRepository mirror,
        ProactiveEventBroker broker,
        IUserContext user,
        Func<DateTimeOffset> clock,
        ILogger<MailDispatcher> logger)
    {
        _drafts = drafts;
        _accounts = accounts;
        _gateway = gateway;
        _sender = sender;
        _mirror = mirror;
        _broker = broker;
        _user = user;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Verschickt den Entwurf, falls er noch geplant ist. False, wenn nichts verschickt wurde.</summary>
    public async Task<bool> SendAsync(long draftId, CancellationToken ct)
    {
        if (!await _drafts.ClaimAsync(draftId, _clock(), ct)) return false;
        var draft = (await _drafts.GetAsync(draftId, ct))!;
        var c = draft.Content;

        SourceAccount account;
        MimeKit.MimeMessage message;
        try
        {
            account = await _accounts.GetAsync(c.AccountId, ct) is { Enabled: true, Kind: ImapObserver.SourceKey } a
                ? a
                : throw new ArgumentException("Das Absender-Postfach ist nicht mehr eingerichtet.");
            MimeKit.MimeMessage? original = null;
            if (c is { Mode: MailDraftModes.Forward, ForwardAttachments: true, RefFolder: { } folder, RefUid: { } uid })
            {
                original = await _gateway.LoadRawAsync(account, folder, uid, ct)
                    ?? throw new ArgumentException("Die Original-Mail mit den Anhängen wurde nicht mehr gefunden.");
            }
            message = MailComposer.Build(account, draft, original);
            await _sender.SendAsync(account, message, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Versand von Entwurf {Id} fehlgeschlagen.", draftId);
            var error = ex is ArgumentException ? ex.Message : SafeError.Describe(ex);
            // Auch beim Herunterfahren den Zustand festhalten.
            await _drafts.FailAsync(draftId, error, _clock(), CancellationToken.None);
            Publish("mail_failed", new { draftId, subject = c.Subject, error });
            return false;
        }

        // Ab hier ist die Mail draußen: Nacharbeiten dürfen fehlschlagen, aber keinen zweiten Versand auslösen.
        await _drafts.DeleteAsync(draftId, sent: true, CancellationToken.None);
        if (!SavesSentItself(account))
        {
            await TryAsync("Kopie in Gesendet", () => _gateway.AppendSentAsync(account, message, ct));
        }
        if (c is { Mode: MailDraftModes.Reply, RefMessageId: { } refMessageId })
        {
            await TryAsync("Antwort-Vermerk", () => _mirror.MarkRepliedAsync(c.AccountId, refMessageId, _clock(), ct));
        }
        if (c is { Mode: MailDraftModes.Reply, RefFolder: { } refFolder, RefUid: { } refUid })
        {
            await TryAsync("Antwort-Markierung",
                () => _gateway.SetFlagsAsync(account, refFolder, [refUid], null, true, null, true, ct));
        }
        if (c is { OriginFolder: { } originFolder, OriginUid: { } originUid })
        {
            await TryAsync("Server-Entwurf aufräumen",
                () => _gateway.MoveAsync(account, originFolder, [originUid], null, MailFolders.Trash, ct));
        }
        // Erst jetzt melden: die offene App lädt daraufhin neu und soll Kopie und Vermerk schon sehen.
        Publish("mail_sent", new { draftId, subject = c.Subject, accountId = c.AccountId });
        return true;
    }

    /// <summary>Diese Anbieter legen per SMTP Gesendetes selbst ab — eine eigene Kopie wäre doppelt.</summary>
    internal static bool SavesSentItself(SourceAccount account)
    {
        var host = ImapCredentials.Parse(account.CredentialsJson).SmtpHost.Trim().ToLowerInvariant();
        return host.EndsWith("gmail.com", StringComparison.Ordinal)
            || host.EndsWith("googlemail.com", StringComparison.Ordinal)
            || host.EndsWith("office365.com", StringComparison.Ordinal)
            || host.EndsWith("outlook.com", StringComparison.Ordinal);
    }

    private async Task TryAsync(string what, Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Nach dem Versand: {What} fehlgeschlagen.", what);
        }
    }

    private void Publish(string name, object data) =>
        _broker.Publish(_user.UserId, new ProactiveEvent(name, JsonSerializer.Serialize(data)));
}

/// <summary>
/// Postausgang: verschickt geplante Mails, sobald sie fällig sind. Auch "sofort" läuft hierüber —
/// mit ein paar Sekunden Vorlauf, damit "Rückgängig" den Versand noch stoppen kann.
/// </summary>
public sealed class MailOutbox : BackgroundService
{
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30);

    private readonly IServiceScopeFactory _scopes;
    private readonly AppDb _db;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ILogger<MailOutbox> _logger;
    private readonly SemaphoreSlim _wake = new(0, 1);

    public MailOutbox(IServiceScopeFactory scopes, AppDb db, Func<DateTimeOffset> clock, ILogger<MailOutbox> logger)
    {
        _scopes = scopes;
        _db = db;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Neue geplante Mail: Wartezeit neu berechnen.</summary>
    public void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // Ist schon geweckt.
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        var recovered = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = MaxWait;
            try
            {
                if (!recovered)
                {
                    await RecoverAsync(stoppingToken);
                    recovered = true;
                }
                var next = await RunDueAsync(stoppingToken);
                if (next is { } due && due - _clock() < wait) wait = due - _clock();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Postausgang: Durchlauf fehlgeschlagen.");
            }

            try
            {
                await _wake.WaitAsync(wait < TimeSpan.FromMilliseconds(100) ? TimeSpan.FromMilliseconds(100) : wait, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Verschickt alles Fällige und liefert den nächsten Termin.</summary>
    public async Task<DateTimeOffset?> RunDueAsync(CancellationToken ct)
    {
        var scheduled = await ListAsync(MailDraftStatus.Scheduled, ct);
        var now = _clock();
        foreach (var item in scheduled.Where(s => s.SendAt <= now).OrderBy(s => s.SendAt))
        {
            using var scope = _scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<IUserContextSetter>().Set(item.UserId);
            await scope.ServiceProvider.GetRequiredService<MailDispatcher>().SendAsync(item.Id, ct);
        }
        return scheduled.Where(s => s.SendAt > now).Min(s => s.SendAt);
    }

    /// <summary>
    /// Nach einem Absturz mitten im Versand ist unklar, ob die Mail draußen ist: nicht erneut senden,
    /// sondern den Nutzer entscheiden lassen.
    /// </summary>
    private async Task RecoverAsync(CancellationToken ct)
    {
        foreach (var item in await ListAsync(MailDraftStatus.Sending, ct))
        {
            using var scope = _scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<IUserContextSetter>().Set(item.UserId);
            await scope.ServiceProvider.GetRequiredService<MailDraftRepository>().FailAsync(
                item.Id,
                "Der Server wurde während des Versands neu gestartet. Bitte unter „Gesendet“ prüfen, ob die Mail raus ist.",
                _clock(), ct);
        }
    }

    private async Task<List<(long Id, string UserId, DateTimeOffset? SendAt)>> ListAsync(string status, CancellationToken ct)
    {
        await using var db = _db.CreateContext();
        var rows = await db.MailDrafts.AsNoTracking().Where(d => d.Status == status)
            .Select(d => new { d.Id, d.UserId, d.SendAt }).ToListAsync(ct);
        return rows.Select(r => (r.Id, r.UserId, r.SendAt)).ToList();
    }
}
