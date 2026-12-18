namespace NauAssist.Backend.Features.Infrastructure.Llm;

/// <summary>Der aktuelle Nutzer hat (noch) kein eigenes Sprachmodell eingerichtet.</summary>
public sealed class LlmNotConfiguredException : Exception
{
    public LlmNotConfiguredException()
        : base("Für diesen Nutzer ist kein Sprachmodell eingerichtet.") { }
}
