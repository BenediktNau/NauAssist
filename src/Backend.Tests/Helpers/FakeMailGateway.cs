using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.Mail;

namespace NauAssist.Backend.Tests.Helpers;

/// <summary>In-Memory-Postfach mit denselben Regeln wie der echte Gateway (Papierkorb-Sperre).</summary>
public sealed class FakeMailGateway : IMailGateway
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
        if (FailMove) throw new InvalidOperationException("IMAP-Move fehlgeschlagen");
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

    private string? Resolve(string name) => name.ToLowerInvariant() switch
    {
        MailFolders.Inbox => InboxName,
        MailFolders.Sent => SentName,
        MailFolders.Trash => TrashName,
        MailFolders.Archive => ArchiveName,
        _ => Folders.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)),
    };
}
