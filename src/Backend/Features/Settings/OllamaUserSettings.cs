using NauAssist.Backend.Features.Infrastructure.Llm;

namespace NauAssist.Backend.Features.Settings;

/// <summary>
/// Verbindungsdaten des Sprachmodells eines Nutzers. Der Name ist historisch: gilt für alle Anbieter.
/// </summary>
public sealed record OllamaUserSettings(
    string Host,
    string? ApiKey,
    int NumCtx,
    double Temperature,
    LlmProvider Provider = LlmProvider.Ollama);
