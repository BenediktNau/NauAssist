namespace NauAssist.Backend.Features.Infrastructure.Llm;

/// <summary>
/// Netzwerk-Vertrauen (Section <c>Network</c>). Hosts auf <see cref="TrustedHosts"/> (z. B. das Ollama
/// oder Mailcow im Heimnetz) dürfen ohne SSRF-Schutz angesprochen werden; alle anderen vom Nutzer
/// eingetragenen Adressen laufen über den gehärteten Client.
/// </summary>
public sealed class NetworkOptions
{
    public string[] TrustedHosts { get; set; } = [];

    /// <summary>Vergleicht nur den Hostnamen (ohne Schema, Port, Pfad), Groß-/Kleinschreibung egal.</summary>
    public bool IsTrusted(string? url)
    {
        if (url is null || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        return TrustedHosts.Any(h => string.Equals(h.Trim(), uri.Host, StringComparison.OrdinalIgnoreCase));
    }
}
