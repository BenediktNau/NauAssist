namespace NauAssist.Backend.Features.Infrastructure.Llm;

/// <summary>Bildformate, die alle angebundenen Anbieter verstehen — erkannt am Inhalt, nicht am Namen.</summary>
public static class ImageFormat
{
    /// <summary>Base64-kodiert bleibt das unter der 5-MB-Grenze je Bild, die manche Anbieter setzen.</summary>
    public const int MaxBytes = 3_700_000;

    /// <summary>MIME-Typ oder null, wenn es kein unterstütztes Bild ist.</summary>
    public static string? Detect(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return "image/jpeg";
        if (data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return "image/png";
        if (data.Length >= 12 && data.StartsWith("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8)) return "image/webp";
        return null;
    }
}
