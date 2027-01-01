using System.Text.RegularExpressions;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using MimeKit;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;

namespace NauAssist.Backend.Features.Mail;

/// <summary>
/// <see cref="IMailGateway"/> über IMAP (MailKit). Connect/Disconnect je Aufruf — wie der
/// bestehende <c>ImapObserver</c>; für Tick- und Chat-Frequenz reicht das.
/// Sonderordner werden über SPECIAL-USE aufgelöst, mit Namens-Fallback.
/// </summary>
public sealed partial class ImapMailGateway : IMailGateway
{
    private const int MaxBodyChars = 6000;
    private const int MaxSnippetChars = 300;

    private readonly MailLogin _login;

    public ImapMailGateway(MailLogin login) => _login = login;

    private static readonly string[] SentNames = ["Sent", "Gesendet", "Sent Items", "Sent Messages", "Gesendete Elemente"];
    private static readonly string[] TrashNames = ["Trash", "Papierkorb", "Deleted Items", "Deleted Messages", "Gelöschte Elemente"];
    private static readonly string[] ArchiveNames = ["Archive", "Archiv", "Archives"];
    private static readonly string[] DraftNames = ["Drafts", "Entwürfe", "Draft"];
    private static readonly string[] JunkNames = ["Junk", "Spam", "Junk E-Mail", "Junk Email", "Bulk Mail"];

    internal static readonly HashSet<string> AutomationHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "List-Unsubscribe", "List-Id", "Precedence", "Auto-Submitted",
    };

    public async Task<MailFetchResult> FetchRecentAsync(SourceAccount account, DateTimeOffset since, CancellationToken ct)
    {
        using var client = await ConnectAsync(account, ct);

        var inbox = await FetchFolderAsync(client.Inbox, since, ct);

        var sentFolder = await ResolveAsync(client, MailFolders.Sent, ct);
        var sent = sentFolder is null
            ? (IReadOnlyList<MailSummary>)Array.Empty<MailSummary>()
            : await FetchFolderAsync(sentFolder, since, ct);

        await client.DisconnectAsync(true, ct);
        return new MailFetchResult(inbox, sent);
    }

    public async Task<IReadOnlyList<string>> ListFoldersAsync(SourceAccount account, CancellationToken ct)
    {
        using var client = await ConnectAsync(account, ct);
        var folders = await AllFoldersAsync(client, ct);
        await client.DisconnectAsync(true, ct);
        return folders.Select(f => f.FullName).ToList();
    }

    public async Task<IReadOnlyList<MailSummary>> SearchAsync(
        SourceAccount account, string folder, string? query, int limit, CancellationToken ct)
    {
        using var client = await ConnectAsync(account, ct);
        var target = await ResolveAsync(client, folder, ct)
            ?? throw new ArgumentException($"Ordner '{folder}' nicht gefunden.");
        await target.OpenAsync(FolderAccess.ReadOnly, ct);

        var search = string.IsNullOrWhiteSpace(query)
            ? SearchQuery.All
            : SearchQuery.SubjectContains(query)
                .Or(SearchQuery.FromContains(query))
                .Or(SearchQuery.ToContains(query))
                .Or(SearchQuery.BodyContains(query));

        var uids = await target.SearchAsync(search, ct);
        var newest = uids.OrderByDescending(u => u.Id).Take(Math.Clamp(limit, 1, 50)).ToList();
        var result = await FetchSummariesAsync(target, newest, ct);

        await client.DisconnectAsync(true, ct);
        return result.OrderByDescending(m => m.ReceivedAt).ToList();
    }

    public async Task<MailContent?> ReadAsync(SourceAccount account, string folder, uint uid, CancellationToken ct)
    {
        using var client = await ConnectAsync(account, ct);
        var target = await ResolveAsync(client, folder, ct)
            ?? throw new ArgumentException($"Ordner '{folder}' nicht gefunden.");
        await target.OpenAsync(FolderAccess.ReadOnly, ct);

        var id = new UniqueId(uid);
        var summaries = await FetchSummariesAsync(target, [id], ct);
        if (summaries.Count == 0)
        {
            await client.DisconnectAsync(true, ct);
            return null;
        }

        var message = await target.GetMessageAsync(id, ct);
        var body = message.TextBody;
        if (string.IsNullOrWhiteSpace(body))
        {
            body = StripHtml(message.HtmlBody ?? "");
        }
        body = body.Trim();
        if (body.Length > MaxBodyChars)
        {
            body = body[..MaxBodyChars] + "…";
        }

        await client.DisconnectAsync(true, ct);
        return new MailContent(summaries[0], body);
    }

    public async Task<MailMoveResult> MoveAsync(
        SourceAccount account,
        string folder,
        uint uid,
        string targetFolder,
        bool createTargetIfMissing,
        bool allowTrashTarget,
        CancellationToken ct,
        MailIdentity? expected = null)
    {
        using var client = await ConnectAsync(account, ct);

        var source = await ResolveAsync(client, folder, ct)
            ?? throw new ArgumentException($"Ordner '{folder}' nicht gefunden.");
        var trash = await ResolveAsync(client, MailFolders.Trash, ct);

        var target = await ResolveAsync(client, targetFolder, ct);
        if (target is null)
        {
            if (!createTargetIfMissing || IsLogicalName(targetFolder))
            {
                throw new ArgumentException($"Zielordner '{targetFolder}' nicht gefunden.");
            }
            target = await CreateFolderPathAsync(client, targetFolder, ct);
        }

        if (!allowTrashTarget && trash is not null && target.FullName == trash.FullName)
        {
            throw new MailPolicyException(
                "Verschieben in den Papierkorb ist nur über die Lösch-Freigabe erlaubt.");
        }
        if (target.FullName == source.FullName)
        {
            throw new ArgumentException("Quell- und Zielordner sind identisch.");
        }

        await source.OpenAsync(FolderAccess.ReadWrite, ct);
        if (expected is not null && source.UidValidity != expected.UidValidity)
        {
            throw new MailPolicyException(
                $"Der Ordner '{source.FullName}' wurde seit dem Vorschlag neu aufgebaut — die Mail ist nicht mehr eindeutig. Bitte neu suchen.");
        }

        var id = new UniqueId(uid);
        var summaries = await FetchSummariesAsync(source, [id], ct);
        if (summaries.Count == 0)
        {
            throw new ArgumentException($"Mail UID {uid} in '{source.FullName}' nicht gefunden.");
        }
        if (expected is not null && !string.Equals(summaries[0].MessageId, expected.MessageId, StringComparison.Ordinal))
        {
            throw new MailPolicyException(
                $"Unter UID {uid} in '{source.FullName}' liegt inzwischen eine andere Mail. Bitte neu suchen.");
        }

        // MoveTo nutzt IMAP MOVE; ohne MOVE-Support kopiert MailKit und entfernt nur
        // genau diese eine UID aus dem Quellordner — die Mail selbst bleibt erhalten.
        await source.MoveToAsync(id, target, ct);
        await client.DisconnectAsync(true, ct);

        var s = summaries[0];
        return new MailMoveResult(s.MessageId, s.Subject, s.FromAddress, source.FullName, target.FullName);
    }

    public async Task SetSeenAsync(SourceAccount account, string folder, uint uid, bool seen, CancellationToken ct)
    {
        using var client = await ConnectAsync(account, ct);
        var target = await ResolveAsync(client, folder, ct)
            ?? throw new ArgumentException($"Ordner '{folder}' nicht gefunden.");
        await target.OpenAsync(FolderAccess.ReadWrite, ct);

        var request = new StoreFlagsRequest(seen ? StoreAction.Add : StoreAction.Remove, MessageFlags.Seen)
        {
            Silent = true,
        };
        await target.StoreAsync(new UniqueId(uid), request, ct);
        await client.DisconnectAsync(true, ct);
    }

    // --- intern ---

    private async Task<MailKit.Net.Imap.ImapClient> ConnectAsync(SourceAccount account, CancellationToken ct)
    {
        var creds = ImapCredentials.Parse(account.CredentialsJson);
        var client = new MailKit.Net.Imap.ImapClient();
        try
        {
            await client.ConnectAsync(
                creds.ImapHost,
                creds.ImapPort,
                creds.ImapSsl ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTlsWhenAvailable,
                ct);
            await _login.AuthenticateAsync(client, creds, account.Id, ct);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    internal static async Task<IReadOnlyList<IMailFolder>> AllFoldersAsync(
        MailKit.Net.Imap.ImapClient client, CancellationToken ct)
    {
        var folders = await client.GetFoldersAsync(client.PersonalNamespaces[0], cancellationToken: ct);
        return folders
            .Where(f => (f.Attributes & (FolderAttributes.NonExistent | FolderAttributes.NoSelect)) == 0)
            .ToList();
    }

    /// <summary>Legt einen (ggf. verschachtelten) Ordner an — Ebene für Ebene, mit dem Trennzeichen des Servers.</summary>
    internal static async Task<IMailFolder> CreateFolderPathAsync(
        MailKit.Net.Imap.ImapClient client, string path, CancellationToken ct)
    {
        var current = client.GetFolder(client.PersonalNamespaces[0]);
        var segments = path.Split(current.DirectorySeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0) throw new ArgumentException("Ungültiger Ordnername.");

        foreach (var segment in segments)
        {
            var children = await current.GetSubfoldersAsync(false, ct);
            current = children.FirstOrDefault(f => f.Name == segment)
                ?? await current.CreateAsync(segment, true, ct);
        }
        return current;
    }

    internal static bool IsLogicalName(string name) =>
        name is MailFolders.Inbox or MailFolders.Sent or MailFolders.Trash or MailFolders.Archive
            or MailFolders.Drafts or MailFolders.Junk;

    /// <summary>Logische Rolle eines Server-Ordners (SPECIAL-USE, sonst nach Namen) oder null.</summary>
    internal static string? KindOf(FolderAttributes attributes, string fullName, string name)
    {
        if (fullName.Equals("INBOX", StringComparison.OrdinalIgnoreCase)) return MailFolders.Inbox;
        if ((attributes & FolderAttributes.Drafts) != 0) return MailFolders.Drafts;
        if ((attributes & FolderAttributes.Sent) != 0) return MailFolders.Sent;
        if ((attributes & FolderAttributes.Archive) != 0) return MailFolders.Archive;
        if ((attributes & FolderAttributes.Junk) != 0) return MailFolders.Junk;
        if ((attributes & FolderAttributes.Trash) != 0) return MailFolders.Trash;
        if ((attributes & FolderAttributes.All) != 0) return MailFolders.All;
        if ((attributes & FolderAttributes.Flagged) != 0) return "flagged";

        bool Is(string[] names) => names.Contains(name, StringComparer.OrdinalIgnoreCase);
        if (Is(DraftNames)) return MailFolders.Drafts;
        if (Is(SentNames)) return MailFolders.Sent;
        if (Is(ArchiveNames)) return MailFolders.Archive;
        if (Is(JunkNames)) return MailFolders.Junk;
        if (Is(TrashNames)) return MailFolders.Trash;
        return null;
    }

    internal static async Task<IMailFolder?> ResolveAsync(
        MailKit.Net.Imap.ImapClient client, string name, CancellationToken ct)
    {
        var key = name.Trim();
        if (key.Equals(MailFolders.Inbox, StringComparison.OrdinalIgnoreCase)) return client.Inbox;

        var lower = key.ToLowerInvariant();
        if (IsLogicalName(lower))
        {
            var (special, attribute, fallbackNames) = lower switch
            {
                MailFolders.Sent => (SpecialFolder.Sent, FolderAttributes.Sent, SentNames),
                MailFolders.Trash => (SpecialFolder.Trash, FolderAttributes.Trash, TrashNames),
                MailFolders.Drafts => (SpecialFolder.Drafts, FolderAttributes.Drafts, DraftNames),
                MailFolders.Junk => (SpecialFolder.Junk, FolderAttributes.Junk, JunkNames),
                _ => (SpecialFolder.Archive, FolderAttributes.Archive, ArchiveNames),
            };

            if ((client.Capabilities & (ImapCapabilities.SpecialUse | ImapCapabilities.XList)) != 0)
            {
                var viaSpecialUse = client.GetFolder(special);
                if (viaSpecialUse is not null) return viaSpecialUse;
            }

            var all = await AllFoldersAsync(client, ct);
            return all.FirstOrDefault(f => (f.Attributes & attribute) != 0)
                ?? all.FirstOrDefault(f => fallbackNames.Contains(f.Name, StringComparer.OrdinalIgnoreCase))
                // Gmail hat keinen Archiv-Ordner: Archivieren heißt dort "Alle Nachrichten".
                ?? (lower == MailFolders.Archive
                    ? all.FirstOrDefault(f => (f.Attributes & FolderAttributes.All) != 0)
                    : null);
        }

        var folders = await AllFoldersAsync(client, ct);
        return folders.FirstOrDefault(f => f.FullName == key)
            ?? folders.FirstOrDefault(f => f.FullName.Equals(key, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<IReadOnlyList<MailSummary>> FetchFolderAsync(
        IMailFolder folder, DateTimeOffset since, CancellationToken ct)
    {
        await folder.OpenAsync(FolderAccess.ReadOnly, ct);
        // IMAP SINCE arbeitet tagesgenau — einen Tag Puffer, gefiltert wird danach exakt.
        var uids = await folder.SearchAsync(SearchQuery.DeliveredAfter(since.UtcDateTime.Date.AddDays(-1)), ct);
        var summaries = await FetchSummariesAsync(folder, uids, ct);
        await folder.CloseAsync(false, ct);
        return summaries.Where(m => m.ReceivedAt >= since).ToList();
    }

    internal static async Task<IReadOnlyList<MailSummary>> FetchSummariesAsync(
        IMailFolder folder, IList<UniqueId> uids, CancellationToken ct)
    {
        if (uids.Count == 0) return Array.Empty<MailSummary>();

        var request = new FetchRequest(
            MessageSummaryItems.UniqueId
            | MessageSummaryItems.Envelope
            | MessageSummaryItems.Flags
            | MessageSummaryItems.InternalDate
            | MessageSummaryItems.References
            | MessageSummaryItems.PreviewText)
        {
            Headers = new HeaderSet(AutomationHeaders),
        };

        var items = await folder.FetchAsync(uids, request, ct);
        var requested = uids.Select(u => u.Id).ToHashSet();
        var result = new List<MailSummary>(items.Count);
        foreach (var item in items)
        {
            // Der Server darf ungefragt Daten anderer Mails mitschicken — nur die angefragten zählen.
            if (!requested.Contains(item.UniqueId.Id)) continue;

            var envelope = item.Envelope;
            if (envelope is null) continue;

            var from = envelope.From.Mailboxes.FirstOrDefault();
            var flags = item.Flags ?? MessageFlags.None;
            // Eingangszeit des Servers, nicht der (vom Absender gesetzte) Date-Header.
            var date = item.InternalDate ?? envelope.Date ?? DateTimeOffset.MinValue;

            result.Add(new MailSummary(
                Folder: folder.FullName,
                UidValidity: folder.UidValidity,
                Uid: item.UniqueId.Id,
                MessageId: NormalizeId(envelope.MessageId),
                InReplyTo: NormalizeId(envelope.InReplyTo),
                References: item.References?.Select(r => NormalizeId(r)!).Where(r => r.Length > 0).ToList()
                    ?? (IReadOnlyList<string>)Array.Empty<string>(),
                FromAddress: from?.Address ?? "",
                FromName: from?.Name ?? "",
                ToAddresses: string.Join(", ", envelope.To.Mailboxes.Select(m => m.Address)),
                Subject: envelope.Subject ?? "",
                Snippet: Truncate(CollapseWhitespace(item.PreviewText ?? ""), MaxSnippetChars),
                ReceivedAt: date.ToUniversalTime(),
                Seen: (flags & MessageFlags.Seen) != 0,
                Answered: (flags & MessageFlags.Answered) != 0,
                Automated: LooksAutomated(item.Headers, from?.Address),
                Newsletter: item.Headers?.Contains("List-Unsubscribe") == true));
        }
        return result;
    }

    internal static bool LooksAutomated(HeaderList? headers, string? fromAddress)
    {
        if (headers is not null)
        {
            if (headers.Contains("List-Unsubscribe") || headers.Contains("List-Id")) return true;

            var precedence = headers["Precedence"];
            if (precedence is not null
                && (precedence.Contains("bulk", StringComparison.OrdinalIgnoreCase)
                    || precedence.Contains("list", StringComparison.OrdinalIgnoreCase)
                    || precedence.Contains("junk", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            var autoSubmitted = headers["Auto-Submitted"];
            if (autoSubmitted is not null && !autoSubmitted.Trim().Equals("no", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return fromAddress is not null && NoReplyRegex().IsMatch(fromAddress);
    }

    internal static string? NormalizeId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return id.Trim().Trim('<', '>').Trim();
    }

    internal static string StripHtml(string html)
    {
        var noTags = Regex.Replace(html, "<[^>]+>", " ");
        return CollapseWhitespace(noTags);
    }

    internal static string CollapseWhitespace(string s) => Regex.Replace(s, "\\s+", " ").Trim();

    internal static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    [GeneratedRegex(@"^(no[-_.]?reply|do[-_.]?not[-_.]?reply|noreply|mailer-daemon|notifications?|newsletter)@",
        RegexOptions.IgnoreCase)]
    private static partial Regex NoReplyRegex();
}
