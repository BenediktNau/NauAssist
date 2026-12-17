using System.Text.Json;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.Chat;

namespace NauAssist.Backend.Features.Mail.Tools;

/// <summary>Verschiebt eine Mail in einen anderen Ordner (Einsortieren/Archivieren). Nie in den Papierkorb.</summary>
public sealed class MoveMailTool : MailToolBase
{
    private readonly IMailGateway _gateway;
    private readonly MailRepository _mails;

    public MoveMailTool(SourceAccountRepository accounts, IMailGateway gateway, MailRepository mails) : base(accounts)
    {
        _gateway = gateway;
        _mails = mails;
    }

    public override string Name => "move_mail";

    public override string Description =>
        "Verschiebt eine Mail in einen anderen Ordner (einsortieren, archivieren). " +
        "Der Papierkorb ist als Ziel gesperrt — Löschen läuft über propose_mail_deletion.";

    public override JsonElement ParameterSchema { get; } = Schema($$"""
        {
          "type": "object",
          "properties": {
            {{RefProperties}},
            "target_folder": { "type": "string", "description": "Zielordner: 'archive', 'inbox' oder ein echter Ordnername." },
            "create_folder": { "type": "boolean", "description": "Zielordner anlegen, falls er fehlt (Default false)." }
          },
          "required": ["folder", "uid", "target_folder"]
        }
        """);

    protected override async Task<object> RunAsync(JsonElement args, CancellationToken ct)
    {
        var account = await ResolveAccountAsync(args, ct);
        var uid = RequiredUid(args);
        var moved = await _gateway.MoveAsync(
            account,
            RequiredString(args, "folder"),
            uid,
            RequiredString(args, "target_folder"),
            createTargetIfMissing: Flag(args, "create_folder"),
            allowTrashTarget: false,
            ct);

        await _mails.RemoveAsync(account.Id, moved.SourceFolder, uid, ct);
        return new { ok = true, subject = moved.Subject, from_folder = moved.SourceFolder, to_folder = moved.TargetFolder };
    }
}

/// <summary>Hakt eine Mail ab: keine Erinnerung mehr, obwohl sie unbeantwortet ist.</summary>
public sealed class DismissMailReminderTool : MailToolBase
{
    private readonly MailRepository _mails;
    private readonly Func<DateTimeOffset> _clock;

    public DismissMailReminderTool(SourceAccountRepository accounts, MailRepository mails, Func<DateTimeOffset> clock)
        : base(accounts)
    {
        _mails = mails;
        _clock = clock;
    }

    public override string Name => "dismiss_mail_reminder";

    public override string Description =>
        "Hakt eine unbeantwortete Mail ab (User will nicht antworten oder hat es anderweitig erledigt) — sie taucht nicht mehr als offen auf.";

    public override JsonElement ParameterSchema { get; } = Schema($$"""
        {
          "type": "object",
          "properties": { {{RefProperties}} },
          "required": ["folder", "uid"]
        }
        """);

    protected override async Task<object> RunAsync(JsonElement args, CancellationToken ct)
    {
        var account = await ResolveAccountAsync(args, ct);
        var ok = await _mails.DismissAsync(account.Id, RequiredString(args, "folder"), RequiredUid(args), _clock(), ct);
        return ok
            ? new { ok = true, error = (string?)null }
            : new { ok = false, error = (string?)"Mail nicht im Überblick gefunden (folder exakt wie in list_unanswered_mails angeben)." };
    }
}

/// <summary>
/// Schritt 1 des Löschens: legt nur einen Antrag an. Gelöscht wird nichts.
/// </summary>
public sealed class ProposeMailDeletionTool : MailToolBase
{
    private const int MaxItems = 50;

    private readonly IMailGateway _gateway;
    private readonly MailDeletionRepository _deletions;
    private readonly Func<DateTimeOffset> _clock;

    public ProposeMailDeletionTool(
        SourceAccountRepository accounts,
        IMailGateway gateway,
        MailDeletionRepository deletions,
        Func<DateTimeOffset> clock) : base(accounts)
    {
        _gateway = gateway;
        _deletions = deletions;
        _clock = clock;
    }

    public override string Name => "propose_mail_deletion";

    public override string Description =>
        "Schlägt Mails zum Löschen vor. Löscht NICHTS, sondern legt einen Antrag an und liefert eine request_id. " +
        "Danach dem User die Mails nennen und um Freigabe bitten; erst nach seiner Zustimmung execute_mail_deletion aufrufen.";

    public override JsonElement ParameterSchema { get; } = Schema("""
        {
          "type": "object",
          "properties": {
            "mails": {
              "type": "array",
              "description": "Die zu löschenden Mails.",
              "items": {
                "type": "object",
                "properties": {
                  "account_id": { "type": "integer" },
                  "folder": { "type": "string" },
                  "uid": { "type": "integer" }
                },
                "required": ["folder", "uid"]
              }
            },
            "reason": { "type": "string", "description": "Kurze Begründung für den Vorschlag." }
          },
          "required": ["mails"]
        }
        """);

    protected override async Task<object> RunAsync(JsonElement args, CancellationToken ct)
    {
        if (!args.TryGetProperty("mails", out var mailsEl) || mailsEl.ValueKind != JsonValueKind.Array || mailsEl.GetArrayLength() == 0)
        {
            throw new ArgumentException("mails ist erforderlich (mindestens eine Mail).");
        }
        if (mailsEl.GetArrayLength() > MaxItems)
        {
            throw new ArgumentException($"Höchstens {MaxItems} Mails pro Antrag.");
        }

        var items = new List<MailDeletionItem>();
        foreach (var el in mailsEl.EnumerateArray())
        {
            var account = await ResolveAccountAsync(el, ct);
            var folder = RequiredString(el, "folder");
            var uid = RequiredUid(el);
            // Vom Server lesen: der Antrag soll zeigen, was wirklich gelöscht würde.
            var mail = await _gateway.ReadAsync(account, folder, uid, ct)
                ?? throw new ArgumentException($"Mail UID {uid} in '{folder}' nicht gefunden.");
            items.Add(new MailDeletionItem(
                account.Id, mail.Summary.Folder, mail.Summary.UidValidity, uid, mail.Summary.MessageId,
                mail.Summary.Subject, mail.Summary.FromAddress));
        }

        var request = await _deletions.CreateAsync(items, OptionalString(args, "reason") ?? "", _clock(), ct);
        return new
        {
            ok = true,
            request_id = request.Id,
            status = "wartet_auf_freigabe",
            mails = items.Select(i => new { from = i.From, subject = i.Subject, folder = i.Folder }),
            next_step = "Nenne dem User diese Mails und frage, ob sie in den Papierkorb sollen. Rufe execute_mail_deletion erst nach seiner Antwort auf.",
        };
    }
}

/// <summary>
/// Schritt 2 des Löschens: verschiebt die Mails eines freigegebenen Antrags in den Papierkorb.
/// Die Freigabe wird im Code geprüft, nicht nur per Prompt: Der Antrag muss älter sein als die
/// User-Nachricht, die den laufenden Chat-Zug ausgelöst hat (<see cref="ChatTurnContext"/>).
/// Damit kann der Agent nie in einem Zug vorschlagen und löschen — auch nicht, wenn parallel
/// eine andere Nachricht eintrifft —, und Hintergrund-Läufe (ohne User-Nachricht) können gar
/// nicht löschen. Verschoben wird nur, wenn unter der UID noch die vorgeschlagene Mail liegt.
/// </summary>
public sealed class ExecuteMailDeletionTool : MailToolBase
{
    private static readonly TimeSpan MaxRequestAge = TimeSpan.FromHours(24);

    private readonly IMailGateway _gateway;
    private readonly MailDeletionRepository _deletions;
    private readonly MailRepository _mails;
    private readonly ChatTurnContext _turn;
    private readonly Func<DateTimeOffset> _clock;

    public ExecuteMailDeletionTool(
        SourceAccountRepository accounts,
        IMailGateway gateway,
        MailDeletionRepository deletions,
        MailRepository mails,
        ChatTurnContext turn,
        Func<DateTimeOffset> clock) : base(accounts)
    {
        _gateway = gateway;
        _deletions = deletions;
        _mails = mails;
        _turn = turn;
        _clock = clock;
    }

    public override string Name => "execute_mail_deletion";

    public override string Description =>
        "Verschiebt die Mails eines Lösch-Antrags in den Papierkorb (wiederherstellbar über restore_mail). " +
        "Nur aufrufen, nachdem der User den Antrag in seiner letzten Nachricht ausdrücklich freigegeben hat.";

    public override JsonElement ParameterSchema { get; } = Schema("""
        {
          "type": "object",
          "properties": {
            "request_id": { "type": "integer", "description": "ID aus propose_mail_deletion." }
          },
          "required": ["request_id"]
        }
        """);

    protected override async Task<object> RunAsync(JsonElement args, CancellationToken ct)
    {
        if (!args.TryGetProperty("request_id", out var idEl) || !idEl.TryGetInt64(out var id))
        {
            throw new ArgumentException("request_id ist erforderlich.");
        }

        var request = await _deletions.GetAsync(id, ct)
            ?? throw new ArgumentException($"Kein Lösch-Antrag mit request_id {id}.");
        if (request.Executed)
        {
            throw new ArgumentException("Dieser Lösch-Antrag wurde bereits ausgeführt.");
        }

        var now = _clock();
        if (now - request.CreatedAt > MaxRequestAge)
        {
            throw new MailPolicyException("Dieser Lösch-Antrag ist abgelaufen — bitte neu vorschlagen.");
        }

        var turnStartedAt = _turn.UserMessageAt;
        if (turnStartedAt is null || turnStartedAt <= request.CreatedAt)
        {
            throw new MailPolicyException(
                "Freigabe fehlt: Der User hat seit dem Antrag noch nicht geantwortet. " +
                "Nenne ihm die Mails und warte auf seine Zustimmung.");
        }

        var trashed = new List<object>();
        var failed = new List<object>();
        foreach (var item in request.Items)
        {
            try
            {
                var account = await ResolveAccountAsync(item.AccountId, ct);
                var moved = await _gateway.MoveAsync(
                    account, item.Folder, item.Uid, MailFolders.Trash,
                    createTargetIfMissing: false, allowTrashTarget: true, ct,
                    expected: new MailIdentity(item.UidValidity, item.MessageId));
                await _deletions.LogTrashedAsync(account.Id, moved, now, ct);
                await _mails.RemoveAsync(account.Id, moved.SourceFolder, item.Uid, ct);
                trashed.Add(new { subject = moved.Subject, from = moved.FromAddress });
            }
            catch (Exception ex) when (ex is ArgumentException or MailPolicyException)
            {
                failed.Add(new { subject = item.Subject, error = ex.Message });
            }
        }

        await _deletions.MarkExecutedAsync(id, now, ct);
        return new { ok = failed.Count == 0, moved_to_trash = trashed, failed };
    }
}

/// <summary>Holt eine Mail aus dem Papierkorb zurück in ihren Ursprungsordner.</summary>
public sealed class RestoreMailTool : MailToolBase
{
    private readonly IMailGateway _gateway;
    private readonly MailDeletionRepository _deletions;
    private readonly Func<DateTimeOffset> _clock;

    public RestoreMailTool(
        SourceAccountRepository accounts,
        IMailGateway gateway,
        MailDeletionRepository deletions,
        Func<DateTimeOffset> clock) : base(accounts)
    {
        _gateway = gateway;
        _deletions = deletions;
        _clock = clock;
    }

    public override string Name => "restore_mail";

    public override string Description =>
        "Stellt eine Mail aus dem Papierkorb wieder her (zurück in den Ursprungsordner, sonst Posteingang). " +
        "Die uid vorher per search_mail mit folder='trash' ermitteln.";

    public override JsonElement ParameterSchema { get; } = Schema("""
        {
          "type": "object",
          "properties": {
            "account_id": { "type": "integer", "description": "ID des Mail-Accounts. Weglassen, wenn es nur ein Postfach gibt." },
            "uid": { "type": "integer", "description": "UID der Mail im Papierkorb (aus search_mail mit folder='trash')." }
          },
          "required": ["uid"]
        }
        """);

    protected override async Task<object> RunAsync(JsonElement args, CancellationToken ct)
    {
        var account = await ResolveAccountAsync(args, ct);
        var uid = RequiredUid(args);

        var inTrash = await _gateway.ReadAsync(account, MailFolders.Trash, uid, ct)
            ?? throw new ArgumentException($"Keine Mail mit UID {uid} im Papierkorb.");
        var entry = await _deletions.FindTrashedAsync(account.Id, inTrash.Summary.MessageId, ct);
        var target = entry?.OriginalFolder ?? MailFolders.Inbox;

        MailMoveResult moved;
        try
        {
            moved = await _gateway.MoveAsync(
                account, MailFolders.Trash, uid, target,
                createTargetIfMissing: false, allowTrashTarget: false, ct);
        }
        catch (ArgumentException) when (target != MailFolders.Inbox)
        {
            // Ursprungsordner existiert nicht mehr — dann in den Posteingang.
            moved = await _gateway.MoveAsync(
                account, MailFolders.Trash, uid, MailFolders.Inbox,
                createTargetIfMissing: false, allowTrashTarget: false, ct);
        }

        if (entry is not null) await _deletions.MarkRestoredAsync(entry.Id, _clock(), ct);
        return new { ok = true, subject = moved.Subject, restored_to = moved.TargetFolder };
    }
}
