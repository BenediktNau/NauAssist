using System.Text.RegularExpressions;

namespace NauAssist.Backend.Features.Mail.Client;

/// <summary>
/// Mailserver legen Mails an <c>name+rechnungen@…</c> von selbst in einen Ordner „Rechnungen“. Ob ein
/// Ordner so entstanden ist, verrät nur die Adresse, an die seine Mails gingen.
/// </summary>
internal static class PlusAddress
{
    /// <summary>Kopfzeilen mit der Zustelladresse. <c>Received</c> („for &lt;…&gt;“) hilft bei Newslettern per Bcc.</summary>
    public static readonly string[] Headers = ["To", "Cc", "Delivered-To", "X-Original-To", "Envelope-To", "Received"];

    /// <summary>Die Plus-Adresse, deren Zusatz so heißt wie der Ordner; sonst null.</summary>
    public static string? Find(string folderName, IEnumerable<string> headerValues)
    {
        var pattern = new Regex(
            $@"[^\s<>"",;:()+]+\+{Regex.Escape(folderName.Trim())}@[a-z0-9.-]+[a-z0-9]",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return headerValues.Select(v => pattern.Match(v)).FirstOrDefault(m => m.Success)?.Value.ToLowerInvariant();
    }
}
