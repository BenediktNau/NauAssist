using AwesomeAssertions;
using NauAssist.Backend.Features.Infrastructure.Llm;

namespace NauAssist.Backend.Tests.Features.Infrastructure.Llm;

public sealed class LlmProviderPresetsTests
{
    [Theory]
    [InlineData(LlmProvider.Ollama, null, false, true, true)]
    [InlineData(LlmProvider.OpenAI, "https://api.openai.com/v1/", true, false, false)]
    [InlineData(LlmProvider.Anthropic, "https://api.anthropic.com/v1/", true, false, false)]
    public void Vorlagen_EntsprechenDerSpec(
        LlmProvider provider, string? baseUrl, bool keyRequired, bool sendNumCtx, bool sendTemperature)
    {
        var p = LlmProviderPresets.For(provider);

        p.FixedBaseUrl.Should().Be(baseUrl);
        p.KeyRequired.Should().Be(keyRequired);
        p.SendNumCtx.Should().Be(sendNumCtx);
        p.SendTemperature.Should().Be(sendTemperature);
    }

    [Fact]
    public void TryParse_IgnoriertGrossKlein()
    {
        LlmProviderPresets.TryParse("OpenAI", out var p).Should().BeTrue();
        p.Should().Be(LlmProvider.OpenAI);
    }

    [Theory]
    [InlineData("gemini")]
    [InlineData("")]
    [InlineData(null)]
    public void TryParse_Unbekannt_False(string? value) =>
        LlmProviderPresets.TryParse(value, out _).Should().BeFalse();

    [Theory]
    [InlineData(LlmProvider.Ollama, "ollama")]
    [InlineData(LlmProvider.OpenAI, "openai")]
    [InlineData(LlmProvider.Anthropic, "anthropic")]
    public void ToKey_IstStabil(LlmProvider provider, string key) =>
        LlmProviderPresets.ToKey(provider).Should().Be(key);

    [Fact]
    public void BaseUrlFor_Ollama_HaengtV1An() =>
        LlmProviderPresets.BaseUrlFor(LlmProvider.Ollama, "http://h:11434/").Should().Be("http://h:11434/v1/");

    [Fact]
    public void BaseUrlFor_Anthropic_IgnoriertNutzerHost() =>
        LlmProviderPresets.BaseUrlFor(LlmProvider.Anthropic, "http://egal").Should().Be("https://api.anthropic.com/v1/");
}
