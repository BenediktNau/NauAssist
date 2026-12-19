namespace NauAssist.Backend.Features.Infrastructure.Llm;

public enum LlmProvider { Ollama, OpenAI, Anthropic }

/// <summary>
/// Feste Vorlage je Anbieter. Alle sprechen die OpenAI-kompatible Chat-Completions-API; die Vorlage
/// bestimmt nur Adresse, Key-Pflicht und welche Ollama-/Sampling-Felder gesendet werden dürfen.
/// </summary>
public sealed record LlmProviderPreset(
    LlmProvider Provider,
    string? FixedBaseUrl,
    bool KeyRequired,
    bool SendNumCtx,
    bool SendTemperature);

public static class LlmProviderPresets
{
    // OpenAI (GPT-5/Reasoning) und neuere Claude-Modelle lehnen abweichende Temperaturen ab;
    // num_ctx ist eine reine Ollama-Option.
    private static readonly LlmProviderPreset Ollama = new(LlmProvider.Ollama, null, false, true, true);
    private static readonly LlmProviderPreset OpenAI = new(LlmProvider.OpenAI, "https://api.openai.com/v1/", true, false, false);
    private static readonly LlmProviderPreset Anthropic = new(LlmProvider.Anthropic, "https://api.anthropic.com/v1/", true, false, false);

    public static LlmProviderPreset For(LlmProvider provider) => provider switch
    {
        LlmProvider.OpenAI => OpenAI,
        LlmProvider.Anthropic => Anthropic,
        _ => Ollama,
    };

    public static bool TryParse(string? value, out LlmProvider provider)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "ollama": provider = LlmProvider.Ollama; return true;
            case "openai": provider = LlmProvider.OpenAI; return true;
            case "anthropic": provider = LlmProvider.Anthropic; return true;
            default: provider = LlmProvider.Ollama; return false;
        }
    }

    public static string ToKey(LlmProvider provider) => provider switch
    {
        LlmProvider.OpenAI => "openai",
        LlmProvider.Anthropic => "anthropic",
        _ => "ollama",
    };

    /// <summary>Basis-URL der Chat-API: feste Anbieter-URL bzw. <c>{host}/v1/</c> bei Ollama.</summary>
    public static string BaseUrlFor(LlmProvider provider, string? userHost) =>
        For(provider).FixedBaseUrl ?? (userHost ?? "").Trim().TrimEnd('/') + "/v1/";
}
