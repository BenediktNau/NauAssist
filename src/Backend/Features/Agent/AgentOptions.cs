namespace NauAssist.Backend.Features.Agent;

public sealed class AgentOptions
{
    public const int MinToolIterations = 1;
    public const int MaxAllowedToolIterations = 50;

    /// <summary>
    /// Vorgabe: so oft darf der Agent pro Nachricht Tools aufrufen, bevor er antworten muss.
    /// Jeder User kann den Wert in den Einstellungen für sich ändern.
    /// </summary>
    public int MaxToolIterations { get; set; } = 15;
}
