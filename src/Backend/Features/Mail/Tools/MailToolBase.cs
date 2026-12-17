using System.Text.Json;
using NauAssist.Backend.Features.Agent;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;

namespace NauAssist.Backend.Features.Mail.Tools;

/// <summary>
/// Gemeinsame Basis der Mail-Tools: Account-Auflösung, Argument-Parsing und einheitliche
/// Fehlerantworten (<c>{ ok: false, error }</c>) statt Exceptions Richtung LLM.
/// </summary>
public abstract class MailToolBase : ITool
{
    protected const string RefProperties = """
        "account_id": { "type": "integer", "description": "ID des Mail-Accounts (aus list_unanswered_mails/search_mail). Weglassen, wenn es nur ein Postfach gibt." },
        "folder": { "type": "string", "description": "Ordner der Mail: 'inbox', 'sent', 'trash', 'archive' oder ein echter Ordnername." },
        "uid": { "type": "integer", "description": "UID der Mail im Ordner (aus list_unanswered_mails/search_mail)." }
        """;

    private readonly SourceAccountRepository _accounts;

    protected MailToolBase(SourceAccountRepository accounts)
    {
        _accounts = accounts;
    }

    public abstract string Name { get; }
    public abstract string Description { get; }
    public abstract JsonElement ParameterSchema { get; }

    protected abstract Task<object> RunAsync(JsonElement args, CancellationToken ct);

    public async Task<JsonElement> ExecuteAsync(JsonElement args, CancellationToken ct)
    {
        try
        {
            return JsonSerializer.SerializeToElement(await RunAsync(args, ct));
        }
        catch (Exception ex) when (ex is ArgumentException or MailPolicyException)
        {
            return JsonSerializer.SerializeToElement(new { ok = false, error = ex.Message });
        }
    }

    protected static JsonElement Schema(string json) => JsonDocument.Parse(json).RootElement;

    /// <summary>Löst den Account auf: explizite ID oder — wenn eindeutig — das einzige IMAP-Postfach.</summary>
    protected async Task<SourceAccount> ResolveAccountAsync(JsonElement args, CancellationToken ct)
    {
        if (args.ValueKind == JsonValueKind.Object
            && args.TryGetProperty("account_id", out var idEl)
            && idEl.TryGetInt64(out var id))
        {
            return await ResolveAccountAsync(id, ct);
        }

        var all = await _accounts.ListEnabledAsync(ImapObserver.SourceKey, ct);
        return all.Count switch
        {
            1 => all[0],
            0 => throw new ArgumentException("Es ist kein Mail-Postfach eingerichtet (Einstellungen → Quellen)."),
            _ => throw new ArgumentException(
                "Mehrere Postfächer vorhanden — account_id angeben: "
                + string.Join(", ", all.Select(a => $"{a.Id} = {a.DisplayName}"))),
        };
    }

    protected async Task<SourceAccount> ResolveAccountAsync(long id, CancellationToken ct)
    {
        var account = await _accounts.GetAsync(id, ct);
        if (account is null || account.Kind != ImapObserver.SourceKey || !account.Enabled)
        {
            throw new ArgumentException($"Kein aktives Mail-Postfach mit account_id {id}.");
        }
        return account;
    }

    protected static string RequiredString(JsonElement args, string name)
    {
        var value = OptionalString(args, name);
        return value ?? throw new ArgumentException($"{name} ist erforderlich.");
    }

    protected static string? OptionalString(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object
            || !args.TryGetProperty(name, out var el)
            || el.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        var s = el.GetString();
        return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    protected static uint RequiredUid(JsonElement args)
    {
        if (args.ValueKind == JsonValueKind.Object
            && args.TryGetProperty("uid", out var el)
            && el.TryGetUInt32(out var uid)
            && uid > 0)
        {
            return uid;
        }
        throw new ArgumentException("uid ist erforderlich.");
    }

    protected static bool Flag(JsonElement args, string name, bool fallback = false)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var el)) return fallback;
        return el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => fallback,
        };
    }

    protected static object Describe(long accountId, MailSummary m) => new
    {
        account_id = accountId,
        folder = m.Folder,
        uid = m.Uid,
        from = string.IsNullOrWhiteSpace(m.FromName) ? m.FromAddress : $"{m.FromName} <{m.FromAddress}>",
        to = m.ToAddresses,
        subject = m.Subject,
        received_at = m.ReceivedAt.ToString("O"),
        snippet = m.Snippet,
        seen = m.Seen,
    };
}
