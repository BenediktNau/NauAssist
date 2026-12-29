using MailKit;
using MailKit.Search;
using MimeKit;
using MimeKit.Utils;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using MailKitImapClient = MailKit.Net.Imap.ImapClient;
using NauAssist.Backend.Features.Mail.Newsletters;

namespace NauAssist.Backend.Features.Mail.Client;

/// <summary><see cref="IMailClientGateway"/> über IMAP, mit wiederverwendeten Verbindungen.</summary>
public sealed class ImapMailClientGateway : IMailClientGateway
{
    private const int MaxTextChars = 200_000;
    private const int MaxHtmlChars = 2_000_000;
    private const int MaxInlineImageBytes = 4_000_000;
    private const int MaxSnippetChars = 200;
    private const int MaxPeopleMails = 200;
    private const int PlusProbeMails = 20;
    private const int MaxNews = 50;

    private const MessageSummaryItems ListItems =
        MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Flags
        | MessageSummaryItems.InternalDate | MessageSummaryItems.BodyStructure | MessageSummaryItems.References;

    /// <summary>Höchstens so viele Mails je Ordner für die Newsletter-Übersicht.</summary>
    private const int MaxNewsletterMails = 2000;

    private readonly ImapConnectionPool _pool;

    public ImapMailClientGateway(ImapConnectionPool pool) => _pool = pool;

    public Task<IReadOnlyList<MailFolderInfo>> FoldersAsync(SourceAccount account, CancellationToken ct) =>
        _pool.UseAsync<IReadOnlyList<MailFolderInfo>>(account, async client =>
        {
            var folders = await client.GetFoldersAsync(
                client.PersonalNamespaces[0], StatusItems.Unread | StatusItems.Count, cancellationToken: ct);
            return folders
                .Where(f => (f.Attributes & (FolderAttributes.NonExistent | FolderAttributes.NoSelect)) == 0)
                .Select(ToInfo)
                .ToList();
        }, ct);

    public Task<MailPage> ListAsync(
        SourceAccount account, string folder, MailListQuery query, uint? beforeUid, int limit, CancellationToken ct) =>
        _pool.UseAsync(account, async client =>
        {
            var target = await ImapMailGateway.ResolveAsync(client, folder, ct);
            // Fehlt z.B. ein Archiv-Ordner, ist die Liste leer — kein Fehler in der Sammelansicht.
            if (target is null) return new MailPage([], false);
            await OpenAsync(client, target, FolderAccess.ReadOnly, ct);
            if (target.Count == 0 || beforeUid <= 1) return new MailPage([], false);

            SearchQuery search = beforeUid is { } before
                ? SearchQuery.Uids(new UniqueIdRange(new UniqueId(1), new UniqueId(before - 1)))
                : SearchQuery.All;
            if (query.UnreadOnly) search = search.And(SearchQuery.NotSeen);
            if (query.FlaggedOnly) search = search.And(SearchQuery.Flagged);
            if (!string.IsNullOrWhiteSpace(query.Text))
            {
                search = search.And(SearchQuery.SubjectContains(query.Text)
                    .Or(SearchQuery.FromContains(query.Text))
                    .Or(SearchQuery.ToContains(query.Text))
                    .Or(SearchQuery.BodyContains(query.Text)));
            }

            var uids = (await target.SearchAsync(search, ct)).OrderByDescending(u => u.Id).ToList();
            var page = uids.Take(limit).ToList();
            return new MailPage(await FetchAsync(target, page, ct), uids.Count > page.Count);
        }, ct);

    public Task<IReadOnlyList<MailContactHit>> PeopleAsync(
        SourceAccount account, string folder, IReadOnlyList<string> nameParts, CancellationToken ct) =>
        _pool.UseAsync<IReadOnlyList<MailContactHit>>(account, async client =>
        {
            var target = await ImapMailGateway.ResolveAsync(client, folder, ct);
            if (target is null || nameParts.Count == 0) return [];
            await OpenAsync(client, target, FolderAccess.ReadOnly, ct);
            if (target.Count == 0) return [];

            var search = nameParts
                .Select(part => MailAddressBook.Spellings(part)
                    .Select(s => SearchQuery.FromContains(s).Or(SearchQuery.ToContains(s)).Or(SearchQuery.CcContains(s)))
                    .Aggregate((a, b) => a.Or(b)))
                .Aggregate<SearchQuery>((a, b) => a.And(b));
            var uids = (await target.SearchAsync(search, ct)).OrderByDescending(u => u.Id).Take(MaxPeopleMails).ToList();
            if (uids.Count == 0) return [];

            var sent = ImapMailGateway.KindOf(target.Attributes, target.FullName, target.Name) == MailFolders.Sent;
            var items = await target.FetchAsync(
                uids, MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.InternalDate, ct);
            return items
                .Where(i => i.Envelope is not null)
                .SelectMany(i => People(i.Envelope!.From).Concat(People(i.Envelope.To)).Concat(People(i.Envelope.Cc))
                    .Select(p => new MailContactHit(
                        p.Name, p.Address, sent, i.InternalDate ?? i.Envelope.Date ?? DateTimeOffset.MinValue)))
                .ToList();
        }, ct);

    public Task<InboxNews> InboxNewsAsync(SourceAccount account, InboxMark? since, CancellationToken ct) =>
        _pool.UseAsync(account, async client =>
        {
            var inbox = await RequireAsync(client, MailFolders.Inbox, ct);
            // Immer frisch öffnen: Zu einem schon offenen Ordner nennt der Server womöglich den alten Stand.
            if (inbox.IsOpen) await inbox.CloseAsync(false, ct);
            await inbox.OpenAsync(FolderAccess.ReadOnly, ct);
            var last = inbox.UidNext is { Id: > 0 } next ? next.Id - 1 : 0;
            var mark = new InboxMark(inbox.UidValidity, last);
            if (since is null || since.UidValidity != mark.UidValidity) return new InboxNews(mark, []);
            if (last <= since.LastUid) return new InboxNews(since, []);

            var uids = (await inbox.SearchAsync(
                    SearchQuery.Uids(new UniqueIdRange(new UniqueId(since.LastUid + 1), new UniqueId(last))), ct))
                .OrderByDescending(u => u.Id).Take(MaxNews).ToList();
            return new InboxNews(mark, await ImapMailGateway.FetchSummariesAsync(inbox, uids, ct));
        }, ct);

    public Task<IReadOnlyList<NewsletterMail>> NewslettersAsync(
        SourceAccount account, IReadOnlyList<string> senders, DateTimeOffset? since, CancellationToken ct) =>
        _pool.UseAsync<IReadOnlyList<NewsletterMail>>(account, async client =>
        {
            var search = senders.Count == 0
                ? SearchQuery.HeaderContains("List-Unsubscribe", "")
                : senders.Select(s => (SearchQuery)SearchQuery.FromContains(s)).Aggregate((a, b) => a.Or(b));
            // IMAP SINCE arbeitet tagesgenau.
            if (since is { } from) search = search.And(SearchQuery.DeliveredAfter(from.UtcDateTime.Date));

            var request = new FetchRequest(
                MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate,
                [.. UnsubscribeInfo.Headers, .. ImapMailGateway.AutomationHeaders]);
            var result = new List<NewsletterMail>();
            var folders = (await ImapMailGateway.AllFoldersAsync(client, ct)).Select(f => (Folder: f, ToInfo(f).Kind)).ToList();
            // Mit „Alle Nachrichten“ (Gmail) taucht dieselbe Mail mehrfach auf: jede nur einmal, möglichst aus ihrem eigentlichen Ordner.
            var seen = folders.Any(f => f.Kind == MailFolders.All) ? new HashSet<string>() : null;
            foreach (var (folder, kind) in folders.OrderBy(f => f.Kind == MailFolders.All))
            {
                if (kind is not (null or MailFolders.Inbox or MailFolders.Archive or MailFolders.All or MailFolders.Junk)
                    || (kind == MailFolders.Junk && senders.Count == 0))
                {
                    continue;
                }
                await OpenAsync(client, folder, FolderAccess.ReadOnly, ct);
                if (folder.Count == 0) continue;
                // Nur die Übersicht ist begrenzt; beim Aufräumen zählen wirklich alle.
                var uids = (await folder.SearchAsync(search, ct)).OrderByDescending(u => u.Id)
                    .Take(since is null ? int.MaxValue : MaxNewsletterMails).ToHashSet();
                foreach (var chunk in uids.Chunk(MaxNewsletterMails))
                foreach (var item in await folder.FetchAsync(chunk, request, ct))
                {
                    // Der Server darf zwischendurch auch Unverlangtes melden.
                    if (!uids.Contains(item.UniqueId)) continue;
                    if (item.Envelope?.From.Mailboxes.FirstOrDefault() is not { } sender) continue;
                    var info = UnsubscribeInfo.Read(item.Headers, kind == MailFolders.Junk);
                    if (info.Method == UnsubscribeMethods.None && !ImapMailGateway.LooksAutomated(item.Headers, sender.Address)) continue;
                    var id = ImapMailGateway.NormalizeId(item.Envelope.MessageId);
                    if (seen is not null && (id is null ? kind == MailFolders.All : !seen.Add(id))) continue;
                    var flags = item.Flags ?? MessageFlags.None;
                    result.Add(new NewsletterMail(
                        folder.FullName, folder.UidValidity, item.UniqueId.Id, id,
                        sender.Address, sender.Name ?? "",
                        (item.InternalDate ?? item.Envelope.Date ?? DateTimeOffset.MinValue).ToUniversalTime(),
                        (flags & MessageFlags.Seen) != 0, (flags & MessageFlags.Flagged) != 0, info));
                }
            }
            return result;
        }, ct);

    public Task<MailFull?> OpenAsync(SourceAccount account, string folder, uint uid, CancellationToken ct) =>
        _pool.UseAsync<MailFull?>(account, async client =>
        {
            var target = await RequireAsync(client, folder, ct);
            await OpenAsync(client, target, FolderAccess.ReadOnly, ct);
            var id = new UniqueId(uid);
            var request = new FetchRequest(ListItems, UnsubscribeInfo.Headers);
            var item = (await target.FetchAsync([id], request, ct)).FirstOrDefault(i => i.UniqueId == id);
            if (item?.Envelope is null) return null;

            var text = await PartTextAsync(target, id, item.TextBody, ct);
            var html = await PartTextAsync(target, id, item.HtmlBody, ct);
            if (html is { Length: > MaxHtmlChars }) html = null;

            if (html is not null)
            {
                html = MailHtml.Sanitize(html, await InlineImagesAsync(target, id, item, html, ct));
                if (string.IsNullOrWhiteSpace(text)) text = MailHtml.ToText(html);
            }
            text = (text ?? "").Trim();
            if (text.Length > MaxTextChars) text = text[..MaxTextChars] + "…";

            return new MailFull(
                ToEntry(target, item, text),
                People(item.Envelope.To),
                People(item.Envelope.Cc),
                People(item.Envelope.ReplyTo),
                item.References?.Select(r => ImapMailGateway.NormalizeId(r)!).Where(r => r is not null).ToList() ?? [],
                text,
                html,
                item.Attachments.Select(ToAttachment).ToList(),
                UnsubscribeInfo.Read(item.Headers, ToInfo(target).Kind == MailFolders.Junk));
        }, ct);

    public Task<MailAttachmentContent?> AttachmentAsync(
        SourceAccount account, string folder, uint uid, string partId, CancellationToken ct) =>
        _pool.UseAsync<MailAttachmentContent?>(account, async client =>
        {
            var target = await RequireAsync(client, folder, ct);
            await OpenAsync(client, target, FolderAccess.ReadOnly, ct);
            var id = new UniqueId(uid);
            var item = (await target.FetchAsync([id], ListItems, ct)).FirstOrDefault(i => i.UniqueId == id);
            var part = item?.Attachments.FirstOrDefault(a => a.PartSpecifier == partId);
            if (part is null) return null;

            var entity = await target.GetBodyPartAsync(id, part, ct);
            using var buffer = new MemoryStream();
            if (entity is MimePart { Content: not null } mime) await mime.Content.DecodeToAsync(buffer, ct);
            else if (entity is MessagePart { Message: not null } nested) await nested.Message.WriteToAsync(buffer, ct);
            var info = ToAttachment(part);
            return new MailAttachmentContent(info.FileName, info.ContentType, buffer.ToArray());
        }, ct);

    public Task SetFlagsAsync(
        SourceAccount account, string folder, IReadOnlyList<uint> uids, uint? uidValidity,
        bool? seen, bool? flagged, bool? answered, CancellationToken ct) =>
        _pool.UseAsync(account, async client =>
        {
            var target = await RequireAsync(client, folder, ct);
            await OpenAsync(client, target, FolderAccess.ReadWrite, ct);
            CheckValidity(target, uidValidity);
            var ids = uids.Select(u => new UniqueId(u)).ToList();
            foreach (var (value, flag) in new[]
                     {
                         (seen, MessageFlags.Seen), (flagged, MessageFlags.Flagged), (answered, MessageFlags.Answered),
                     })
            {
                if (value is null) continue;
                await target.StoreAsync(
                    ids, new StoreFlagsRequest(value.Value ? StoreAction.Add : StoreAction.Remove, flag) { Silent = true }, ct);
            }
            return true;
        }, ct);

    public Task<MailClientMove> MoveAsync(
        SourceAccount account, string folder, IReadOnlyList<uint> uids, uint? uidValidity,
        string target, CancellationToken ct) =>
        _pool.UseAsync(account, async client =>
        {
            var source = await RequireAsync(client, folder, ct);
            var destination = await ImapMailGateway.ResolveAsync(client, target, ct);
            if (destination is null)
            {
                // Archiv/Spam/Papierkorb anlegen, falls das Postfach noch keinen hat.
                var name = target.ToLowerInvariant() switch
                {
                    MailFolders.Archive => "Archive",
                    MailFolders.Junk => "Junk",
                    MailFolders.Trash => "Trash",
                    _ => throw new ArgumentException($"Zielordner '{target}' nicht gefunden."),
                };
                destination = await ImapMailGateway.CreateFolderPathAsync(client, name, ct);
            }
            if (destination.FullName == source.FullName) return new MailClientMove(destination.FullName, uids);

            await OpenAsync(client, source, FolderAccess.ReadWrite, ct);
            CheckValidity(source, uidValidity);
            var map = await source.MoveToAsync(uids.Select(u => new UniqueId(u)).ToList(), destination, ct);
            return new MailClientMove(destination.FullName, map.Destination.Select(u => u.Id).ToList());
        }, ct);

    public Task<uint?> FindAsync(SourceAccount account, string folder, string messageId, CancellationToken ct) =>
        _pool.UseAsync<uint?>(account, async client =>
        {
            var target = await ImapMailGateway.ResolveAsync(client, folder, ct);
            if (target is null) return null;
            await OpenAsync(client, target, FolderAccess.ReadOnly, ct);
            var hits = await target.SearchAsync(SearchQuery.HeaderContains("Message-Id", messageId), ct);
            return hits.Count == 0 ? null : hits.Max(u => u.Id);
        }, ct);

    public Task<MailFolderInfo> CreateFolderAsync(SourceAccount account, string name, CancellationToken ct) =>
        _pool.UseAsync(account, async client => ToInfo(await ImapMailGateway.CreateFolderPathAsync(client, name, ct)), ct);

    public Task<IReadOnlyDictionary<string, string>> PlusFoldersAsync(
        SourceAccount account, IReadOnlyList<MailFolderInfo> folders, CancellationToken ct) =>
        _pool.UseAsync<IReadOnlyDictionary<string, string>>(account, async client =>
        {
            var wanted = folders.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var folder in (await ImapMailGateway.AllFoldersAsync(client, ct)).Where(f => wanted.Contains(f.FullName)))
            {
                await OpenAsync(client, folder, FolderAccess.ReadOnly, ct);
                if (folder.Count == 0) continue;
                var items = await folder.FetchAsync(
                    Math.Max(0, folder.Count - PlusProbeMails), -1,
                    new FetchRequest(MessageSummaryItems.UniqueId, PlusAddress.Headers), ct);
                var address = PlusAddress.Find(folder.Name, items.SelectMany(i => i.Headers ?? []).Select(h => h.Value));
                if (address is not null) result[folder.FullName] = address;
            }
            return result;
        }, ct);

    public Task<MailFolderInfo> RenameFolderAsync(SourceAccount account, string folder, string name, CancellationToken ct) =>
        _pool.UseAsync(account, async client =>
        {
            var target = await RequireOwnAsync(client, folder, ct);
            if (name.Contains(target.DirectorySeparator)) throw new ArgumentException($"Der Name darf kein „{target.DirectorySeparator}“ enthalten.");
            if (target.Name == name) return ToInfo(target);
            var parent = target.ParentFolder ?? client.GetFolder(client.PersonalNamespaces[0]);
            var path = parent.FullName.Length == 0 ? name : parent.FullName + target.DirectorySeparator + name;
            if ((await ImapMailGateway.AllFoldersAsync(client, ct)).Any(f => f != target && f.FullName.Equals(path, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException($"Einen Ordner „{name}“ gibt es schon.");
            }
            if (target.IsOpen) await target.CloseAsync(false, ct);
            await target.RenameAsync(parent, name, ct);
            return ToInfo(target);
        }, ct);

    public Task DeleteFolderAsync(SourceAccount account, string folder, CancellationToken ct) =>
        _pool.UseAsync(account, async client =>
        {
            var target = await RequireOwnAsync(client, folder, ct);
            var prefix = target.FullName + target.DirectorySeparator;
            if ((await ImapMailGateway.AllFoldersAsync(client, ct)).Any(f => f.FullName.StartsWith(prefix, StringComparison.Ordinal)))
            {
                throw new ArgumentException("Der Ordner hat Unterordner. Bitte zuerst diese löschen.");
            }

            await OpenAsync(client, target, FolderAccess.ReadWrite, ct);
            var uids = await target.SearchAsync(SearchQuery.All, ct);
            if (uids.Count > 0)
            {
                var trash = await ImapMailGateway.ResolveAsync(client, MailFolders.Trash, ct)
                    ?? await ImapMailGateway.CreateFolderPathAsync(client, "Trash", ct);
                await target.MoveToAsync(uids, trash, ct);
                // Nur einen wirklich leeren Ordner löschen: Was noch darin liegt, wäre endgültig weg.
                if ((await target.SearchAsync(SearchQuery.All, ct)).Count > 0)
                {
                    throw new MailPolicyException("Es liegen noch Mails im Ordner. Bitte noch einmal versuchen.");
                }
            }
            await target.CloseAsync(false, ct);
            await target.DeleteAsync(ct);
            return true;
        }, ct);

    public Task<MimeMessage?> LoadRawAsync(SourceAccount account, string folder, uint uid, CancellationToken ct) =>
        _pool.UseAsync<MimeMessage?>(account, async client =>
        {
            var target = await RequireAsync(client, folder, ct);
            await OpenAsync(client, target, FolderAccess.ReadOnly, ct);
            var hit = await target.FetchAsync([new UniqueId(uid)], MessageSummaryItems.UniqueId, ct);
            return hit.Count == 0 ? null : await target.GetMessageAsync(new UniqueId(uid), ct);
        }, ct);

    public Task AppendSentAsync(SourceAccount account, MimeMessage message, CancellationToken ct) =>
        _pool.UseAsync(account, async client =>
        {
            var sent = await ImapMailGateway.ResolveAsync(client, MailFolders.Sent, ct)
                ?? await ImapMailGateway.CreateFolderPathAsync(client, "Sent", ct);
            await sent.AppendAsync(new AppendRequest(message, MessageFlags.Seen), ct);
            return true;
        }, ct);

    // --- intern ---

    private static async Task<IMailFolder> RequireAsync(MailKitImapClient client, string folder, CancellationToken ct) =>
        await ImapMailGateway.ResolveAsync(client, folder, ct)
        ?? throw new ArgumentException($"Ordner '{folder}' nicht gefunden.");

    private static async Task<IMailFolder> RequireOwnAsync(MailKitImapClient client, string folder, CancellationToken ct)
    {
        var target = await RequireAsync(client, folder, ct);
        return ToInfo(target).Kind is null
            ? target
            : throw new MailPolicyException("Diesen Ordner braucht dein Postfach, er lässt sich nicht ändern.");
    }

    /// <summary>Öffnet den Ordner; ist er von der letzten Nutzung noch offen, holt ein NOOP neue Mails.</summary>
    private static async Task OpenAsync(MailKitImapClient client, IMailFolder folder, FolderAccess access, CancellationToken ct)
    {
        if (folder.IsOpen && folder.Access >= access) await client.NoOpAsync(ct);
        else await folder.OpenAsync(access, ct);
    }

    private static void CheckValidity(IMailFolder folder, uint? expected)
    {
        if (expected is { } e && folder.UidValidity != e)
        {
            throw new MailPolicyException("Der Ordner wurde auf dem Server neu aufgebaut — bitte die Liste neu laden.");
        }
    }

    private static MailFolderInfo ToInfo(IMailFolder f) =>
        new(f.FullName, f.Name, ImapMailGateway.KindOf(f.Attributes, f.FullName, f.Name), Math.Max(0, f.Unread), Math.Max(0, f.Count));

    private static async Task<IReadOnlyList<MailListEntry>> FetchAsync(IMailFolder folder, List<UniqueId> uids, CancellationToken ct)
    {
        if (uids.Count == 0) return [];
        var requested = uids.ToHashSet();
        var items = await folder.FetchAsync(uids, ListItems | MessageSummaryItems.PreviewText, ct);
        return items
            .Where(i => i.Envelope is not null && requested.Contains(i.UniqueId))
            .OrderByDescending(i => i.UniqueId.Id)
            .Select(i => ToEntry(folder, i, i.PreviewText ?? ""))
            .ToList();
    }

    private static MailListEntry ToEntry(IMailFolder folder, IMessageSummary item, string preview)
    {
        var envelope = item.Envelope!;
        var from = envelope.From.Mailboxes.FirstOrDefault();
        var flags = item.Flags ?? MessageFlags.None;
        return new MailListEntry(
            folder.FullName,
            folder.UidValidity,
            item.UniqueId.Id,
            ImapMailGateway.NormalizeId(envelope.MessageId),
            from?.Address ?? "",
            from?.Name ?? "",
            string.Join(", ", envelope.To.Mailboxes.Select(m => string.IsNullOrWhiteSpace(m.Name) ? m.Address : m.Name)),
            envelope.Subject ?? "",
            ImapMailGateway.Truncate(ImapMailGateway.CollapseWhitespace(preview), MaxSnippetChars),
            (item.InternalDate ?? envelope.Date ?? DateTimeOffset.MinValue).ToUniversalTime(),
            (flags & MessageFlags.Seen) != 0,
            (flags & MessageFlags.Flagged) != 0,
            (flags & MessageFlags.Answered) != 0,
            item.Attachments.Any());
    }

    private static List<MailPerson> People(InternetAddressList list) =>
        list.Mailboxes.Select(m => new MailPerson(m.Name ?? "", m.Address)).ToList();

    private static MailAttachmentInfo ToAttachment(BodyPartBasic part)
    {
        var type = part.ContentType.MimeType;
        var name = part.FileName;
        if (string.IsNullOrWhiteSpace(name)) name = type == "message/rfc822" ? "Nachricht.eml" : "Anhang";
        // Octets zählt die kodierte Größe; base64 ist um ein Drittel größer als die Datei.
        var size = string.Equals(part.ContentTransferEncoding, "base64", StringComparison.OrdinalIgnoreCase)
            ? part.Octets * 3L / 4
            : part.Octets;
        return new MailAttachmentInfo(part.PartSpecifier, name, type, size);
    }

    private static async Task<string?> PartTextAsync(IMailFolder folder, UniqueId id, BodyPartText? part, CancellationToken ct) =>
        part is null ? null : (await folder.GetBodyPartAsync(id, part, ct) as TextPart)?.Text;

    /// <summary>Eingebettete Bilder (cid:) als data:-URI — nur die, die der HTML-Teil auch benutzt.</summary>
    private static async Task<IReadOnlyDictionary<string, string>> InlineImagesAsync(
        IMailFolder folder, UniqueId id, IMessageSummary item, string html, CancellationToken ct)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        long budget = MaxInlineImageBytes;
        foreach (var part in item.BodyParts)
        {
            if (string.IsNullOrEmpty(part.ContentId) || !part.ContentType.IsMimeType("image", "*")) continue;
            var cid = MimeUtils.EnumerateReferences(part.ContentId).FirstOrDefault() ?? part.ContentId.Trim('<', '>');
            if (part.Octets > budget || !html.Contains("cid:" + cid, StringComparison.OrdinalIgnoreCase)) continue;
            budget -= part.Octets;

            if (await folder.GetBodyPartAsync(id, part, ct) is not MimePart { Content: not null } mime) continue;
            using var buffer = new MemoryStream();
            await mime.Content.DecodeToAsync(buffer, ct);
            result[cid] = $"data:{part.ContentType.MimeType};base64,{Convert.ToBase64String(buffer.ToArray())}";
        }
        return result;
    }
}
