using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;

namespace NauAssist.Backend.Features.Mail.Client;

/// <summary>Ein Vorkommen einer Person in einer Mail. <see cref="Sent"/>: der User hat ihr geschrieben.</summary>
public sealed record MailContactHit(string Name, string Address, bool Sent, DateTimeOffset At);

/// <summary>Eine Adresse aus den bisherigen Mails und das Postfach, in dem sie vorkommt.</summary>
public sealed record MailContact(string Name, string Address, long AccountId);

/// <summary>
/// Ergebnis der Suche nach dem genannten Empfänger. <see cref="Address"/> ist nur gesetzt, wenn klar ist,
/// wer gemeint ist; sonst wählt der User aus <see cref="Matches"/>. <see cref="Incomplete"/>: nicht alle
/// Mails konnten durchsucht werden.
/// </summary>
public sealed record MailRecipient(string Name, string? Address, IReadOnlyList<MailContact> Matches, bool Incomplete = false);

/// <summary>
/// Findet zu einem Namen die Mailadresse in den bisherigen Mails. Adressen kommen nur von dort oder
/// wörtlich vom User — nie vom Modell. Spam und Papierkorb zählen nicht.
/// </summary>
public sealed partial class MailAddressBook
{
    private const int MaxMatches = 5;
    private const int MaxOtherFolders = 30;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static readonly string[] MainFolders = [MailFolders.Sent, MailFolders.Inbox, MailFolders.Archive];

    private static readonly HashSet<string> Titles = new(StringComparer.Ordinal)
    {
        "frau", "herr", "herrn", "familie", "dr", "prof", "den", "die", "das", "der", "dem", "an", "meine", "meinen", "meiner", "meinem",
    };

    private readonly SourceAccountRepository _accounts;
    private readonly IMailClientGateway _gateway;
    private readonly ILogger<MailAddressBook> _logger;

    public MailAddressBook(SourceAccountRepository accounts, IMailClientGateway gateway, ILogger<MailAddressBook> logger)
    {
        _accounts = accounts;
        _gateway = gateway;
        _logger = logger;
    }

    /// <summary>
    /// Sucht <paramref name="recipient"/> zuerst im Postfach <paramref name="accountId"/>, dann in den anderen.
    /// Null, wenn der Name nicht in <paramref name="userText"/> steht — sonst könnte eine fremde Mail
    /// oder das Modell den Empfänger bestimmen.
    /// </summary>
    public async Task<MailRecipient?> FindAsync(string? recipient, string userText, long? accountId, CancellationToken ct)
    {
        var name = (recipient ?? "").ReplaceLineEndings(" ").Trim().Trim('"', '„', '“', '.', ',', ':', '<', '>').Trim();
        if (name.Length is 0 or > 100) return null;

        if (MailComposer.IsAddress(name))
        {
            return AddressPattern().Matches(userText).Any(m => m.Value.Equals(name, StringComparison.OrdinalIgnoreCase))
                ? new MailRecipient(name, name, [])
                : null;
        }

        var tokens = Tokens(name);
        var said = Fold(userText);
        if (tokens.Count == 0 || !tokens.All(t => said.Contains(Fold(t), StringComparison.Ordinal))) return null;

        var accounts = (await _accounts.ListEnabledAsync(ImapObserver.SourceKey, ct)).OrderByDescending(a => a.Id == accountId).ToList();
        var own = accounts.Select(OwnAddress).ToHashSet(StringComparer.OrdinalIgnoreCase);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        var incomplete = false;
        foreach (var account in accounts)
        {
            var (hits, complete) = await SearchAccountAsync(account, tokens, own, limit.Token, ct);
            incomplete |= !complete;
            if (Rank(name, tokens, hits, account.Id) is { } found) return found with { Incomplete = incomplete };
        }
        return new MailRecipient(name, null, [], incomplete);
    }

    private async Task<(List<MailContactHit> Hits, bool Complete)> SearchAccountAsync(
        SourceAccount account, IReadOnlyList<string> tokens, HashSet<string> own, CancellationToken limit, CancellationToken ct)
    {
        var hits = new List<MailContactHit>();
        var complete = true;

        async Task SearchAsync(string folder)
        {
            try
            {
                var people = await _gateway.PeopleAsync(account, folder, tokens, limit);
                hits.AddRange(people.Where(p =>
                    MailComposer.IsAddress(p.Address) && !own.Contains(p.Address) && !Robot().IsMatch(p.Address)
                    && Score(tokens, p.Name, p.Address) > 0));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                complete = false;
                _logger.LogWarning(ex, "Adresssuche: Ordner in Postfach {AccountId} nicht durchsucht.", account.Id);
            }
        }

        foreach (var folder in MainFolders) await SearchAsync(folder);
        if (hits.Count > 0 || limit.IsCancellationRequested) return (hits, complete);

        // Einsortierte Mails: erst nachsehen, wenn die üblichen Ordner nichts hergeben.
        try
        {
            var others = (await _gateway.FoldersAsync(account, limit)).Where(f => f.Kind is null && f.Total > 0).Take(MaxOtherFolders);
            foreach (var folder in others)
            {
                if (limit.IsCancellationRequested) return (hits, false);
                await SearchAsync(folder.Path);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            complete = false;
            _logger.LogWarning(ex, "Adresssuche: Ordner von Postfach {AccountId} nicht lesbar.", account.Id);
        }
        return (hits, complete);
    }

    /// <summary>Wem der User schon geschrieben hat, steht vorn — den Anzeigenamen einer Mail kann jeder frei wählen.</summary>
    private static MailRecipient? Rank(string name, IReadOnlyList<string> tokens, List<MailContactHit> hits, long accountId)
    {
        var people = hits
            .GroupBy(h => h.Address, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var newest = g.OrderByDescending(h => h.At).ToList();
                return new
                {
                    newest[0].Address,
                    Name = newest.Select(h => h.Name.Trim()).FirstOrDefault(n => n.Length > 0) ?? "",
                    Score = g.Max(h => Score(tokens, h.Name, h.Address)),
                    Sent = g.Count(h => h.Sent),
                    Last = newest[0].At,
                };
            })
            .ToList();
        if (people.Count == 0) return null;

        // „Anna“ meint Anna, nicht Annalena — solange es eine Anna gibt.
        var best = people.Max(p => p.Score);
        var ranked = people.Where(p => p.Score == best)
            .OrderByDescending(p => p.Sent).ThenByDescending(p => p.Last).ToList();

        var samePerson = tokens.Count > 1
            || ranked.Select(p => string.Join(' ', Words(p.Name).Order(StringComparer.Ordinal))).Distinct().Count() == 1;
        var clear = ranked.Count == 1 || (samePerson && ranked[0].Sent > 0);
        return new MailRecipient(
            name,
            clear ? ranked[0].Address : null,
            ranked.Take(MaxMatches).Select(p => new MailContact(p.Name, p.Address, accountId)).ToList());
    }

    /// <summary>3: alle Wörter stehen so im Namen oder vor dem @, 2: als Wortanfang, 1: irgendwo in der Adresse, 0: passt nicht.</summary>
    internal static int Score(IReadOnlyList<string> tokens, string name, string address)
    {
        var folded = tokens.Select(Fold).ToList();
        var local = Fold(address.Split('@')[0]);
        var words = Words(name).Concat(Words(local)).ToHashSet(StringComparer.Ordinal);
        if (folded.All(words.Contains)) return 3;
        if (folded.All(t => t.Length > 2 && words.Any(w => w.StartsWith(t, StringComparison.Ordinal)))) return 2;
        // luisebauer@… bzw. info@druckerei-klar.de
        return folded.Count > 1 && folded.All(t => t.Length > 2 && Fold(address).Contains(t, StringComparison.Ordinal))
            || folded is [{ Length: > 4 } only] && Fold(address.Split('@')[^1]).Contains(only, StringComparison.Ordinal)
            ? 1
            : 0;
    }

    /// <summary>Die Wörter des Namens ohne Anrede und Titel.</summary>
    internal static IReadOnlyList<string> Tokens(string name) =>
        Separators().Split(name).Where(w => w.Length > 1 && !Titles.Contains(w.ToLowerInvariant())).Distinct().Take(5).ToList();

    /// <summary>
    /// Schreibweisen für die Suche am Server: Müller, Mueller und Muller sind dort verschiedene Wörter.
    /// </summary>
    internal static IReadOnlyList<string> Spellings(string token)
    {
        var umlauts = Transcribed().Replace(token.ToLowerInvariant(), m => m.Value[0] switch { 'a' => "ä", 'o' => "ö", _ => "ü" });
        return new[] { token.ToLowerInvariant(), Fold(token), umlauts }.Distinct().ToList();
    }

    private static IEnumerable<string> Words(string s) => Separators().Split(Fold(s)).Where(w => w.Length > 0);

    /// <summary>Kleinschreibung, Umlaute ausgeschrieben, ohne Akzente.</summary>
    internal static string Fold(string s)
    {
        var lower = s.Normalize(NormalizationForm.FormC).ToLowerInvariant()
            .Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss");
        var sb = new StringBuilder(lower.Length);
        foreach (var c in lower.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        }
        return sb.ToString();
    }

    private static string OwnAddress(SourceAccount account)
    {
        try
        {
            return ImapCredentials.Parse(account.CredentialsJson).EffectiveFromAddress;
        }
        catch (ArgumentException)
        {
            return "";
        }
    }

    [GeneratedRegex(@"[^\p{L}\p{M}\p{N}]+")]
    private static partial Regex Separators();

    // Nicht in „Bauer“ oder „neue“: dort gehört das u bzw. e zum Laut davor.
    [GeneratedRegex("(?<![aeq])ue|ae|oe")]
    private static partial Regex Transcribed();

    [GeneratedRegex(@"no-?_?\.?reply|do-?_?not-?_?reply|mailer-daemon|postmaster@|bounce", RegexOptions.IgnoreCase)]
    private static partial Regex Robot();

    [GeneratedRegex(@"[^\s<>,;:()""„“]+@[\p{L}\p{N}.-]*[\p{L}\p{N}]")]
    private static partial Regex AddressPattern();
}
