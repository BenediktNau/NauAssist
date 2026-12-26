using System.Text.Json;

namespace NauAssist.Backend.Features.Agent.Tools;

/// <summary>
/// Schreibt in den Entwurf, den der Nutzer gerade offen hat. Wie <see cref="PresentProposalsTool"/> ein
/// reines Oberflächen-Tool: der AgentRunner fängt den Aufruf ab und reicht den Text an den Client weiter.
/// Angeboten wird es nur, wenn ein Entwurf offen ist. Es kann nichts versenden.
/// </summary>
public sealed class SetMailDraftTool : ITool
{
    public const string ToolName = "set_mail_draft";

    public string Name => ToolName;

    public string Description =>
        "Ersetzt den Text des Mail-Entwurfs, den der User gerade offen hat. Immer den vollständigen Text übergeben. " +
        "Der User sieht die Änderung sofort, kann sie rückgängig machen und verschickt selbst.";

    public JsonElement ParameterSchema { get; } = JsonDocument.Parse("""
        {
          "type": "object",
          "properties": {
            "text": { "type": "string", "description": "Vollständiger neuer Mailtext, Absätze mit Leerzeile, kein Markdown." },
            "subject": { "type": "string", "description": "Neuer Betreff — nur, wenn er sich ändern soll." }
          },
          "required": ["text"]
        }
        """).RootElement;

    public Task<JsonElement> ExecuteAsync(JsonElement args, CancellationToken ct) =>
        throw new InvalidOperationException("set_mail_draft wird vom AgentRunner abgefangen.");
}
