using System.Security.Cryptography;
using System.Text;
using MailKit;
using MailKit.Security;
using NauAssist.Backend.Features.AutonomousAgent.Sources;
using NauAssist.Backend.Features.AutonomousAgent.Sources.Imap;
using MailKitImapClient = MailKit.Net.Imap.ImapClient;

namespace NauAssist.Backend.Features.Mail.Client;

/// <summary>
/// Hält angemeldete IMAP-Verbindungen kurz offen, damit Blättern und Öffnen im Mail-Client nicht
/// jedes Mal TLS und Login kosten. Schlüssel ist Postfach + Zugangsdaten-Hash: nach einer Änderung
/// der Zugangsdaten wird keine alte Verbindung wiederverwendet.
/// </summary>
public sealed class ImapConnectionPool : IDisposable
{
    private const int MaxIdlePerAccount = 2;
    private static readonly TimeSpan MaxIdle = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan ProbeAfter = TimeSpan.FromSeconds(10);

    private readonly object _lock = new();
    private readonly Dictionary<string, List<(MailKitImapClient Client, DateTime Since)>> _idle = new();
    private readonly Timer _sweep;

    private readonly MailLogin _login;

    public ImapConnectionPool(MailLogin login)
    {
        _login = login;
        _sweep = new Timer(_ => Sweep(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
    }

    public async Task<T> UseAsync<T>(SourceAccount account, Func<MailKitImapClient, Task<T>> work, CancellationToken ct)
    {
        var key = Key(account);
        var client = await RentAsync(key, ct) ?? await ConnectAsync(account, ct);
        try
        {
            var result = await work(client);
            Return(key, client);
            return result;
        }
        catch
        {
            // Zustand unklar (Abbruch mitten im Kommando) — nicht zurücklegen.
            client.Dispose();
            throw;
        }
    }

    private async Task<MailKitImapClient?> RentAsync(string key, CancellationToken ct)
    {
        while (true)
        {
            (MailKitImapClient Client, DateTime Since) entry;
            lock (_lock)
            {
                if (!_idle.TryGetValue(key, out var list) || list.Count == 0) return null;
                entry = list[^1];
                list.RemoveAt(list.Count - 1);
            }

            var client = entry.Client;
            try
            {
                if (client.IsConnected && client.IsAuthenticated)
                {
                    if (DateTime.UtcNow - entry.Since > ProbeAfter) await client.NoOpAsync(ct);
                    return client;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                client.Dispose();
                throw;
            }
            catch
            {
                // Verbindung vom Server beendet — nächste probieren bzw. neu verbinden.
            }
            client.Dispose();
        }
    }

    private void Return(string key, MailKitImapClient client)
    {
        if (client.IsConnected && client.IsAuthenticated)
        {
            lock (_lock)
            {
                if (!_idle.TryGetValue(key, out var list)) _idle[key] = list = [];
                if (list.Count < MaxIdlePerAccount)
                {
                    list.Add((client, DateTime.UtcNow));
                    return;
                }
            }
        }
        client.Dispose();
    }

    private void Sweep()
    {
        List<MailKitImapClient> dead = [];
        lock (_lock)
        {
            foreach (var (key, list) in _idle.ToArray())
            {
                foreach (var e in list.Where(e => DateTime.UtcNow - e.Since > MaxIdle).ToList())
                {
                    list.Remove(e);
                    dead.Add(e.Client);
                }
                if (list.Count == 0) _idle.Remove(key);
            }
        }
        foreach (var c in dead) c.Dispose();
    }

    private async Task<MailKitImapClient> ConnectAsync(SourceAccount account, CancellationToken ct)
    {
        var creds = ImapCredentials.Parse(account.CredentialsJson);
        var client = new MailKitImapClient { Timeout = 30_000 };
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

    private static string Key(SourceAccount a) =>
        $"{a.Id}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(a.CredentialsJson)))}";

    public void Dispose()
    {
        _sweep.Dispose();
        lock (_lock)
        {
            foreach (var e in _idle.Values.SelectMany(l => l)) e.Client.Dispose();
            _idle.Clear();
        }
    }
}
