using System.Text.RegularExpressions;
using MimeKit;
using NauAssist.Backend.Features.Mail.Client;

namespace NauAssist.Backend.Features.Mail.Newsletters;

/// <summary>Wie sich ein Absender abbestellen lässt.</summary>
public static class UnsubscribeMethods
{
    /// <summary>Ein Aufruf genügt (RFC 8058).</summary>
    public const string OneClick = "oneclick";

    /// <summary>Per Mail an die genannte Adresse.</summary>
    public const string Mail = "mail";

    /// <summary>Nur über eine Webseite — den letzten Klick macht der Nutzer.</summary>
    public const string Web = "web";

    public const string None = "none";
}

public sealed record UnsubscribeMail(string Address, string Subject, string Body);

/// <param name="Page">Adresse für den Browser, falls es eine gibt.</param>
/// <param name="Suspicious">Spam oder gefälschter Absender: Abbestellen verriete nur, dass die Adresse gelesen wird.</param>
public sealed partial record UnsubscribeInfo(
    string Method, Uri? OneClick = null, UnsubscribeMail? Mail = null, Uri? Page = null, bool Suspicious = false)
{
    public static readonly UnsubscribeInfo None = new(UnsubscribeMethods.None);

    /// <summary>Kopfzeilen, die <see cref="Read"/> braucht.</summary>
    public static readonly string[] Headers =
    [
        "List-Unsubscribe", "List-Unsubscribe-Post", "Authentication-Results", "X-Spam-Flag", "X-Spam",
    ];

    public static UnsubscribeInfo Read(HeaderList? headers, bool inJunk)
    {
        if (headers is null) return None with { Suspicious = inJunk };
        var suspicious = inJunk || LooksForged(headers);
        var targets = All(headers, "List-Unsubscribe").SelectMany(Targets).ToList();

        var pages = targets
            .Select(t => Uri.TryCreate(t, UriKind.Absolute, out var u) ? u : null)
            .OfType<Uri>()
            .Where(u => (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) && u.UserInfo.Length == 0)
            .OrderByDescending(u => u.Scheme == Uri.UriSchemeHttps)
            .ToList();
        var page = pages.FirstOrDefault();
        var oneClick = page?.Scheme == Uri.UriSchemeHttps
            && All(headers, "List-Unsubscribe-Post").Any(v => v.Contains("List-Unsubscribe=One-Click", StringComparison.OrdinalIgnoreCase))
                ? page
                : null;
        var mail = targets.Select(ParseMailto).FirstOrDefault(m => m is not null);

        var method = oneClick is not null ? UnsubscribeMethods.OneClick
            : mail is not null ? UnsubscribeMethods.Mail
            : page is not null ? UnsubscribeMethods.Web
            : UnsubscribeMethods.None;
        return new UnsubscribeInfo(method, oneClick, mail, page, suspicious);
    }

    private static IEnumerable<string> All(HeaderList headers, string field) =>
        headers.Where(h => h.Field.Equals(field, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value ?? "");

    private static IEnumerable<string> Targets(string value)
    {
        var bracketed = BracketRegex().Matches(value).Select(m => m.Groups[1].Value).ToList();
        // Manche Versender lassen die vorgeschriebenen Klammern weg.
        return (bracketed.Count > 0 ? bracketed : value.Split(',').ToList())
            .Select(t => WhitespaceRegex().Replace(t, "")) // Lange Adressen sind umbrochen.
            .Where(t => t.Length > 0);
    }

    private static UnsubscribeMail? ParseMailto(string target)
    {
        const string scheme = "mailto:";
        if (!target.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) return null;
        var parts = target[scheme.Length..].Split('?', 2);
        var address = Uri.UnescapeDataString(parts[0]);
        if (!MailComposer.IsAddress(address)) return null;

        // Nur Betreff und Text übernehmen: cc/bcc gäben dem Absender weitere Empfänger in die Hand.
        string Field(string name) => parts.Length < 2
            ? ""
            : parts[1].Split('&').Select(p => p.Split('=', 2))
                .Where(p => p.Length == 2 && p[0].Equals(name, StringComparison.OrdinalIgnoreCase))
                .Select(p => Uri.UnescapeDataString(p[1])).FirstOrDefault() ?? "";
        var subject = Field("subject");
        return new UnsubscribeMail(address, subject.Length > 0 ? subject : "unsubscribe", Field("body"));
    }

    private static bool LooksForged(HeaderList headers) =>
        All(headers, "Authentication-Results").Any(v => ForgedRegex().IsMatch(v))
        || All(headers, "X-Spam-Flag").Concat(All(headers, "X-Spam"))
            .Any(v => v.TrimStart().StartsWith("yes", StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex("<([^<>]+)>", RegexOptions.CultureInvariant)]
    private static partial Regex BracketRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    // RFC 8601 erlaubt Leerzeichen und Kommentare um das Gleichheitszeichen.
    [GeneratedRegex(@"\bdmarc\s*(?:\([^()]*\)\s*)*=\s*(?:\([^()]*\)\s*)*fail\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForgedRegex();
}

/// <summary>Eine Newsletter-Mail aus der Übersicht über alle Ordner.</summary>
public sealed record NewsletterMail(
    string Folder, uint UidValidity, uint Uid, string? MessageId, string FromAddress, string FromName,
    DateTimeOffset ReceivedAt, bool Seen, bool Flagged, UnsubscribeInfo Unsubscribe);
