using System.Text.Json;
using NauAssist.Backend.Features.Agent;
using NauAssist.Backend.Features.Mail.Newsletters;

namespace NauAssist.Backend.Features.Mail.Tools;

/// <summary>Zeigt Newsletter als Auswahlkarte im Chat. Abbestellen kann nur der Nutzer, mit einem Klick auf der Karte.</summary>
public sealed class ShowNewslettersTool : INewsletterTool
{
    public const string ToolName = "show_newsletters";

    private const int MaxShown = 40;

    private readonly NewsletterService _newsletters;

    public ShowNewslettersTool(NewsletterService newsletters) => _newsletters = newsletters;

    public string Name => ToolName;

    public string Description =>
        "Zeigt dem User im Chat eine Auswahlkarte mit seinen Newslettern der letzten sechs Monate. Er hakt an und bestellt dort selbst mit einem Klick ab. " +
        "Für 'Bestell X ab', 'Welche Newsletter bekomme ich?' und 'Welche lese ich nie?'. Das Tool selbst bestellt nichts ab.";

    public JsonElement ParameterSchema => JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "senders": { "type": "array", "items": { "type": "string" }, "description": "Namen oder Adressen der Absender, die der User nennt, z.B. ['Zalando']. Weglassen für alle Newsletter." },
            "never_read": { "type": "boolean", "description": "Nur Newsletter, von denen der User keine einzige Mail gelesen hat." },
            "account_id": { "type": "integer", "description": "Nur dieses Postfach. Weglassen für alle." }
          }
        }
        """).RootElement;

    public async Task<NewsletterToolResult> ExecuteWithNewslettersAsync(JsonElement args, CancellationToken ct)
    {
        var senders = new List<string>();
        long? accountId = null;
        var neverRead = false;
        if (args.ValueKind == JsonValueKind.Object)
        {
            if (args.TryGetProperty("senders", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                senders = list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String)
                    .Select(e => e.GetString()!.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
            }
            if (args.TryGetProperty("account_id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var parsed)) accountId = parsed;
            neverRead = args.TryGetProperty("never_read", out var never) && never.ValueKind == JsonValueKind.True;
        }

        var overview = await _newsletters.ListAsync(senders, neverRead, accountId, ct);
        var shown = overview.Senders.Take(MaxShown).ToList();
        var result = JsonSerializer.SerializeToElement(new
        {
            card_shown = shown.Count > 0,
            message = shown.Count > 0
                ? "Die Karte steht im Chat. Es ist noch nichts abbestellt: Der User wählt aus und klickt selbst."
                : "Nichts gefunden, keine Karte gezeigt.",
            total = overview.Senders.Count,
            unreachable_accounts = overview.FailedAccounts,
            newsletters = shown.Select(s => new
            {
                name = s.Name,
                address = s.Address,
                mails = s.Count,
                read = s.Read,
                last = s.LastAt.ToString("yyyy-MM-dd"),
                how = s.Suspicious ? "verdächtig: nicht abbestellen, lieber aussortieren" : s.Method switch
                {
                    UnsubscribeMethods.OneClick => "ein Klick",
                    UnsubscribeMethods.Mail => "Abbestell-Mail nach Klick",
                    UnsubscribeMethods.Web => "nur über die Webseite des Absenders",
                    _ => "bietet kein Abbestellen an, nur aussortieren",
                },
            }),
        });
        return new NewsletterToolResult(result, shown);
    }
}
