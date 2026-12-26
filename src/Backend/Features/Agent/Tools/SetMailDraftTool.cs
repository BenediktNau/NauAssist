using System.Text.Json;

namespace NauAssist.Backend.Features.Agent.Tools;

/// <summary>
/// Schreibt in den Entwurf, den der Nutzer gerade offen hat, oder öffnet einen neuen. Wie <see cref="PresentProposalsTool"/> ein
/// reines Oberflächen-Tool: der AgentRunner fängt den Aufruf ab und reicht den Text an den Client weiter.
/// Angeboten wird es nur, wenn ein Entwurf offen ist oder der Client einen öffnen kann. Es kann nichts versenden.
/// </summary>
public sealed class SetMailDraftTool : ITool
{
    public const string ToolName = "set_mail_draft";

    public string Name => ToolName;

    public string Description =>
        "Schreibt den Mail-Entwurf: ersetzt den Text des offenen Entwurfs oder öffnet einen neuen, wenn keiner offen ist. " +
        "Immer den vollständigen Text übergeben. Nennt der User einen Empfänger, gib ihn als recipient an — seine Adresse " +
        "sucht das Tool selbst in den bisherigen Mails. " +
        "Der User sieht die Änderung sofort, kann sie rückgängig machen und verschickt selbst.";

    public JsonElement ParameterSchema { get; } = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "text": { "type": "string", "description": "Vollständiger neuer Mailtext, Absätze mit Leerzeile, kein Markdown." },
            "subject": { "type": "string", "description": "Betreff — bei einem neuen Entwurf immer, sonst nur, wenn er sich ändern soll." },
            "recipient": { "type": "string", "description": "Name (oder Adresse) des Empfängers genau so, wie der User ihn genannt hat. Weglassen, wenn er keinen nennt. Nie eine Adresse erfinden." }
          },
          "required": ["text"]
        }
        """).RootElement;

    public Task<JsonElement> ExecuteAsync(JsonElement args, CancellationToken ct) =>
        throw new InvalidOperationException("set_mail_draft wird vom AgentRunner abgefangen.");
}
