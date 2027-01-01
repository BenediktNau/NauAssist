using NauAssist.Backend.Features.AutonomousAgent.Sources;
using MimeKit;
using NauAssist.Backend.Features.Mail;
using NauAssist.Backend.Features.Mail.Client;
using NauAssist.Backend.Features.Mail.Newsletters;

namespace NauAssist.Backend.Tests.Helpers;

/// <summary>In-Memory-Postfach mit denselben Regeln wie der echte Gateway (Papierkorb-Sperre).</summary>
public sealed class FakeMailGateway : IMailGateway, IMailClientGateway
{
    public const string InboxName = "INBOX";
    public const string SentName = "Sent";
    public const string TrashName = "Trash";
    public const string ArchiveName = "Archive";

    private uint _nextUid = 1000;

    public Dictionary<string, List<MailSummary>> Folders { get; } = new()
    {
        [InboxName] = [],
        [SentName] = [],
        [TrashName] = [],
        [ArchiveName] = [],
    };

    public bool FailFetch { get; set; }
    public bool FailMove { get; set; }

    /// <summary>Nur aus diesem Ordner scheitert das Verschieben.</summary>
    public string? FailMoveFrom { get; set; }
    public int MoveCalls { get; private set; }
    public List<(string Folder, uint Uid, bool Seen)> SeenCalls { get; } = [];

    public MailSummary Add(
        string folder,
        uint uid,
        string subject,
        DateTimeOffset receivedAt,
        string from = "anna@example.org",
        string? messageId = null,
        string? inReplyTo = null,
        string[]? references = null,
        bool answered = false,
        bool automated = false)
    {
        var mail = new MailSummary(
            folder, 1, uid, messageId ?? $"msg-{uid}@example.org", inReplyTo, references ?? [],
            from, "Anna", "me@example.org", subject, $"Snippet {subject}", receivedAt,
            Seen: false, Answered: answered, Automated: automated);
        Folders[folder].Add(mail);
        return mail;
    }

    public Task<MailFetchResult> FetchRecentAsync(SourceAccount account, DateTimeOffset since, CancellationToken ct)
    {
        if (FailFetch) throw new InvalidOperationException("IMAP nicht erreichbar");
        return Task.FromResult(new MailFetchResult(
            Folders[InboxName].Where(m => m.ReceivedAt >= since).ToList(),
            Folders[SentName].Where(m => m.ReceivedAt >= since).ToList()));
    }

    public Task<IReadOnlyList<string>> ListFoldersAsync(SourceAccount account, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<string>>(Folders.Keys.ToList());

    public Task<IReadOnlyList<MailSummary>> SearchAsync(
        SourceAccount account, string folder, string? query, int limit, CancellationToken ct)
    {
        var name = Resolve(folder) ?? throw new ArgumentException($"Ordner '{folder}' nicht gefunden.");
        var hits = Folders[name]
            .Where(m => query is null
                || m.Subject.Contains(query, StringComparison.OrdinalIgnoreCase)
                || m.FromAddress.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.ReceivedAt)
            .Take(limit)
            .ToList();
        return Task.FromResult<IReadOnlyList<MailSummary>>(hits);
    }

    public Task<MailContent?> ReadAsync(SourceAccount account, string folder, uint uid, CancellationToken ct)
    {
        var name = Resolve(folder) ?? throw new ArgumentException($"Ordner '{folder}' nicht gefunden.");
        var mail = Folders[name].FirstOrDefault(m => m.Uid == uid);
        return Task.FromResult(mail is null ? null : new MailContent(mail, $"Body {mail.Subject}"));
    }

    public Task<MailMoveResult> MoveAsync(
        SourceAccount account, string folder, uint uid, string targetFolder,
        bool createTargetIfMissing, bool allowTrashTarget, CancellationToken ct, MailIdentity? expected = null)
    {
        MoveCalls++;
        if (FailMove || (FailMoveFrom is not null && folder == FailMoveFrom)) throw new InvalidOperationException("IMAP-Move fehlgeschlagen");
        var source = Resolve(folder) ?? throw new ArgumentException($"Ordner '{folder}' nicht gefunden.");
        var target = Resolve(targetFolder);
        if (target is null)
        {
            if (!createTargetIfMissing) throw new ArgumentException($"Zielordner '{targetFolder}' nicht gefunden.");
            Folders[targetFolder] = [];
            target = targetFolder;
        }
        if (!allowTrashTarget && target == TrashName)
        {
            throw new MailPolicyException("Verschieben in den Papierkorb ist nur über die Lösch-Freigabe erlaubt.");
        }

        var mail = Folders[source].FirstOrDefault(m => m.Uid == uid)
            ?? throw new ArgumentException($"Mail UID {uid} in '{source}' nicht gefunden.");
        if (expected is not null && (mail.UidValidity != expected.UidValidity || mail.MessageId != expected.MessageId))
        {
            throw new MailPolicyException($"Unter UID {uid} in '{source}' liegt inzwischen eine andere Mail.");
        }
        Folders[source].Remove(mail);
        Folders[target].Add(mail with { Folder = target, Uid = _nextUid++ });
        return Task.FromResult(new MailMoveResult(mail.MessageId, mail.Subject, mail.FromAddress, source, target));
    }

    public Task SetSeenAsync(SourceAccount account, string folder, uint uid, bool seen, CancellationToken ct)
    {
        SeenCalls.Add((folder, uid, seen));
        return Task.CompletedTask;
    }

    // --- Mail-Client ---

    /// <summary>Ganze Nachrichten für <see cref="LoadRawAsync"/>; ohne Eintrag wird eine einfache erzeugt.</summary>
    public Dictionary<uint, MimeMessage> Raw { get; } = [];
    public List<MimeMessage> SentCopies { get; } = [];
    public List<(string Folder, uint Uid)> AnsweredCalls { get; } = [];
    public HashSet<long> BrokenAccounts { get; } = [];
    public HashSet<long> RejectedLogins { get; } = [];

    /// <summary>Beschränkt einen Ordnerinhalt auf Postfächer (sonst sieht jedes Konto alles).</summary>
    public Func<SourceAccount, MailSummary, bool> Visible { get; set; } = (_, _) => true;

    public Task<IReadOnlyList<MailFolderInfo>> FoldersAsync(SourceAccount account, CancellationToken ct)
    {
        Check(account);
        return Task.FromResult<IReadOnlyList<MailFolderInfo>>(Folders.Select(f => new MailFolderInfo(
            f.Key, f.Key, ImapMailGateway.KindOf(MailKit.FolderAttributes.None, f.Key, f.Key),
            f.Value.Count(m => !m.Seen), f.Value.Count)).ToList());
    }

    public Task<MailPage> ListAsync(
        SourceAccount account, string folder, MailListQuery query, uint? beforeUid, int limit, CancellationToken ct)
    {
        Check(account);
        var hits = Folders[Resolve(folder)!]
            .Where(m => Visible(account, m) && (beforeUid is null || m.Uid < beforeUid))
            .Where(m => query.Text is null || m.Subject.Contains(query.Text, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.Uid)
            .ToList();
        return Task.FromResult(new MailPage(hits.Take(limit).Select(Entry).ToList(), hits.Count > limit));
    }

    /// <summary>Personen je Postfach und Ordner für <see cref="PeopleAsync"/> (Postfach null = alle).</summary>
    public List<(long? AccountId, string Folder, MailContactHit Hit)> People { get; } = [];

    public Task<IReadOnlyList<MailContactHit>> PeopleAsync(
        SourceAccount account, string folder, IReadOnlyList<string> nameParts, CancellationToken ct)
    {
        Check(account);
        return Task.FromResult<IReadOnlyList<MailContactHit>>(People
            .Where(p => (p.AccountId is null || p.AccountId == account.Id) && p.Folder == Resolve(folder)).Select(p => p.Hit).ToList());
    }

    public Task<InboxNews> InboxNewsAsync(SourceAccount account, InboxMark? since, CancellationToken ct)
    {
        Check(account);
        var inbox = Folders[InboxName].Where(m => Visible(account, m)).ToList();
        var mark = new InboxMark(1, Math.Max(since?.LastUid ?? 0, inbox.Select(m => m.Uid).DefaultIfEmpty(0u).Max()));
        return Task.FromResult(new InboxNews(mark, since is null ? [] : inbox.Where(m => m.Uid > since.LastUid).ToList()));
    }

    public Task<MailFull?> OpenAsync(SourceAccount account, string folder, uint uid, CancellationToken ct)
    {
        Check(account);
        var mail = Folders[Resolve(folder)!].FirstOrDefault(m => m.Uid == uid);
        return Task.FromResult(mail is null
            ? null
            : new MailFull(
                Entry(mail), [new("", mail.ToAddresses)], [], [], mail.References, $"Body {mail.Subject}", null, [],
                Unsubscribe.GetValueOrDefault(uid)));
    }

    /// <summary>Abbestell-Angaben je UID.</summary>
    public Dictionary<uint, UnsubscribeInfo> Unsubscribe { get; } = [];

    public Task<IReadOnlyList<NewsletterMail>> NewslettersAsync(
        SourceAccount account, IReadOnlyList<string> senders, DateTimeOffset? since, CancellationToken ct)
    {
        Check(account);
        return Task.FromResult<IReadOnlyList<NewsletterMail>>(Folders
            .Where(f => f.Key is not (SentName or TrashName)).SelectMany(f => f.Value)
            .Where(m => Visible(account, m) && (since is null || m.ReceivedAt >= since))
            .Where(m => senders.Count == 0
                ? Unsubscribe.ContainsKey(m.Uid)
                : (Unsubscribe.ContainsKey(m.Uid) || m.Automated)
                  && senders.Any(s => $"{m.FromName} {m.FromAddress}".Contains(s, StringComparison.OrdinalIgnoreCase)))
            .Select(m => new NewsletterMail(
                m.Folder, m.UidValidity, m.Uid, m.MessageId, m.FromAddress, m.FromName, m.ReceivedAt, m.Seen, false,
                Unsubscribe.GetValueOrDefault(m.Uid) ?? UnsubscribeInfo.None))
            .ToList());
    }

    public Task<MailAttachmentContent?> AttachmentAsync(
        SourceAccount account, string folder, uint uid, string partId, CancellationToken ct) =>
        Task.FromResult<MailAttachmentContent?>(new("seite.html", "text/html", "<script>1</script>"u8.ToArray()));

    public Task SetFlagsAsync(
        SourceAccount account, string folder, IReadOnlyList<uint> uids, uint? uidValidity,
        bool? seen, bool? flagged, bool? answered, CancellationToken ct)
    {
        Check(account);
        foreach (var uid in uids)
        {
            if (seen is not null) SeenCalls.Add((folder, uid, seen.Value));
            if (answered == true) AnsweredCalls.Add((folder, uid));
        }
        return Task.CompletedTask;
    }

    public async Task<MailClientMove> MoveAsync(
        SourceAccount account, string folder, IReadOnlyList<uint> uids, uint? uidValidity, string target, CancellationToken ct)
    {
        Check(account);
        var result = new List<uint>();
        var name = target;
        foreach (var uid in uids)
        {
            name = (await MoveAsync(account, folder, uid, target, false, allowTrashTarget: true, ct)).TargetFolder;
            result.Add(_nextUid - 1);
        }
        return new MailClientMove(name, result);
    }

    public Task<uint?> FindAsync(SourceAccount account, string folder, string messageId, CancellationToken ct) =>
        Task.FromResult(Folders[Resolve(folder)!].FirstOrDefault(m => m.MessageId == messageId)?.Uid);

    public Task<MailFolderInfo> CreateFolderAsync(SourceAccount account, string name, CancellationToken ct)
    {
        Folders[name] = [];
        return Task.FromResult(new MailFolderInfo(name, name, null, 0, 0));
    }

    /// <summary>Plus-Adressen je Ordner für <see cref="PlusFoldersAsync"/>.</summary>
    public Dictionary<string, string> PlusFolders { get; } = [];
    public List<string> PlusProbes { get; } = [];

    public Task<IReadOnlyDictionary<string, string>> PlusFoldersAsync(
        SourceAccount account, IReadOnlyList<MailFolderInfo> folders, CancellationToken ct)
    {
        Check(account);
        PlusProbes.AddRange(folders.Select(f => f.Path));
        return Task.FromResult<IReadOnlyDictionary<string, string>>(
            PlusFolders.Where(p => folders.Any(f => f.Path == p.Key)).ToDictionary(p => p.Key, p => p.Value));
    }

    public Task<MailFolderInfo> RenameFolderAsync(SourceAccount account, string folder, string name, CancellationToken ct)
    {
        Check(account);
        Folders.Remove(folder, out var mails);
        Folders[name] = mails!;
        return Task.FromResult(new MailFolderInfo(name, name, null, 0, mails!.Count));
    }

    public Task DeleteFolderAsync(SourceAccount account, string folder, CancellationToken ct)
    {
        Check(account);
        Folders.Remove(folder);
        return Task.CompletedTask;
    }

    public Task<MimeMessage?> LoadRawAsync(SourceAccount account, string folder, uint uid, CancellationToken ct)
    {
        if (Raw.TryGetValue(uid, out var raw)) return Task.FromResult<MimeMessage?>(raw);
        var mail = Folders[Resolve(folder)!].FirstOrDefault(m => m.Uid == uid);
        if (mail is null) return Task.FromResult<MimeMessage?>(null);
        var message = new MimeMessage { Subject = mail.Subject, MessageId = mail.MessageId!, Body = new TextPart("plain") { Text = "Inhalt" } };
        message.From.Add(MailboxAddress.Parse(mail.FromAddress));
        return Task.FromResult<MimeMessage?>(message);
    }

    public Task AppendSentAsync(SourceAccount account, MimeMessage message, CancellationToken ct)
    {
        SentCopies.Add(message);
        return Task.CompletedTask;
    }

    private void Check(SourceAccount account)
    {
        if (BrokenAccounts.Contains(account.Id)) throw new IOException("Postfach nicht erreichbar");
        if (RejectedLogins.Contains(account.Id)) throw new MailKit.Security.AuthenticationException("Anmeldung abgelehnt");
    }

    private static MailListEntry Entry(MailSummary m) => new(
        m.Folder, m.UidValidity, m.Uid, m.MessageId, m.FromAddress, m.FromName, m.ToAddresses, m.Subject, m.Snippet,
        m.ReceivedAt, m.Seen, false, m.Answered, false);

    private string? Resolve(string name) => name.ToLowerInvariant() switch
    {
        MailFolders.Inbox => InboxName,
        MailFolders.Sent => SentName,
        MailFolders.Trash => TrashName,
        MailFolders.Archive => ArchiveName,
        _ => Folders.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)),
    };
}

/// <summary>Merkt sich verschickte Mails, statt sie zu versenden.</summary>
public sealed class FakeMailSender : IMailSender
{
    public List<(SourceAccount Account, MimeMessage Message)> Sent { get; } = [];
    public Exception? Fail { get; set; }

    public Task SendAsync(SourceAccount account, MimeMessage message, CancellationToken ct)
    {
        if (Fail is not null) throw Fail;
        lock (Sent) Sent.Add((account, message));
        return Task.CompletedTask;
    }
}
