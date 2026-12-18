using System.Text.Json;

namespace NauAssist.Backend.Features.Infrastructure.Llm;

/// <summary>
/// Auswahl des HTTP-Clients für LLM-Aufrufe (Chat und Verbindungstest).
/// Hosts auf <see cref="NetworkOptions.TrustedHosts"/> (typischerweise das Ollama im LAN) sind vertraut.
/// Jeder andere vom User eingetragene Host läuft über den SSRF-gehärteten Client
/// (<see cref="NauAssist.Backend.Features.Web.SsrfGuard"/>), damit ein User den Server nicht als Türöffner ins interne
/// Netz nutzen kann. Ohne Auth (Single-User) gibt es keine fremden User ⇒ kein Filter.
/// </summary>
public static class LlmHttp
{
    public const string TrustedClientName = "Ollama";
    public const string GuardedClientName = "LlmGuarded";

    public static string ClientNameFor(string url, NetworkOptions network, bool authEnabled)
    {
        if (!authEnabled) return TrustedClientName;
        return network.IsTrusted(url) ? TrustedClientName : GuardedClientName;
    }

    /// <summary>Obergrenze für die Antwort des Verbindungstests (Modell-Liste).</summary>
    public const int MaxTagsResponseBytes = 1024 * 1024;

    /// <summary>
    /// Liest die Modellnamen aus einer <c>/api/tags</c>-Antwort, höchstens
    /// <paramref name="maxBytes"/> Bytes. Größere Antworten ⇒ <see cref="InvalidDataException"/>,
    /// damit ein vom User gewählter Host den Server nicht mit riesigen Antworten belastet.
    /// </summary>
    public static async Task<string[]> ReadModelNamesAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > maxBytes)
                throw new InvalidDataException($"Antwort größer als {maxBytes} Bytes.");
            buffer.Write(chunk, 0, read);
        }

        buffer.Position = 0;
        using var doc = await JsonDocument.ParseAsync(buffer, cancellationToken: ct);
        // Ollama: {"models":[{"name":…}]}; OpenAI/Anthropic: {"data":[{"id":…}]}
        var root = doc.RootElement;
        if (root.TryGetProperty("models", out var arr) && arr.ValueKind == JsonValueKind.Array)
            return Names(arr, "name");
        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            return Names(data, "id");
        return [];

        static string[] Names(JsonElement array, string prop) => array.EnumerateArray()
            .Select(m => m.ValueKind == JsonValueKind.Object && m.TryGetProperty(prop, out var n) ? n.GetString() : null)
            .Where(n => n is not null).Cast<string>().ToArray();
    }
}
