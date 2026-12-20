using System.Text.Json;
using MimeKit;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Storage;

namespace Saddlebag.Core.Sync;

/// <summary>A message written now, to be sent later.</summary>
public sealed class OutboxEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string AccountId { get; set; } = "";
    public DateTime SendAt { get; set; }
    public string Subject { get; set; } = "";
    public string To { get; set; } = "";
    /// <summary>The message this answers (location id), marked Answered once it goes.</summary>
    public long? ReplyToLocationId { get; set; }
    /// <summary>Last failure (offline, password changed…); it's retried with growing gaps.</summary>
    public string? LastError { get; set; }
    public int Attempts { get; set; }
    public DateTime? RetryAt { get; set; }
}

/// <summary>
/// Send later: the finished message waits on this PC (outbox folder in the data folder) and goes at its time,
/// as long as Saddlebag is running (in the tray is enough). Anything that came due while it was closed goes at the next start.
/// </summary>
public sealed class OutboxService(MailActions actions, AccountStore accounts, MailIndex index)
{
    private static string Dir => Path.Combine(AppPaths.DataRoot, "outbox");
    private static string ListFile => Path.Combine(Dir, "outbox.json");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<OutboxEntry> _entries = Load();

    public IReadOnlyList<OutboxEntry> Entries => _entries;
    public event Action? Changed;
    /// <summary>Problems worth logging (the app's log lives outside Core).</summary>
    public Action<string, Exception>? Error { get; set; }

    public OutboxEntry Schedule(AccountConfig account, MimeMessage message, DateTime sendAt, long? replyToLocationId)
    {
        Directory.CreateDirectory(Dir);
        var e = new OutboxEntry
        {
            AccountId = account.Id, SendAt = sendAt, Subject = message.Subject ?? "", ReplyToLocationId = replyToLocationId,
            To = string.Join(", ", message.To.Mailboxes.Concat(message.Cc.Mailboxes).Select(m => string.IsNullOrWhiteSpace(m.Name) ? m.Address : m.Name)),
        };
        message.WriteTo(MessageFile(e));
        lock (_entries) { _entries.Add(e); Save(); }
        Changed?.Invoke();
        return e;
    }

    public MimeMessage LoadMessage(OutboxEntry e) => MimeMessage.Load(MessageFile(e));

    /// <summary>Takes a message out of the outbox (to edit it, or not send it at all).</summary>
    public void Remove(OutboxEntry e)
    {
        try { lock (_entries) { _entries.RemoveAll(x => x.Id == e.Id); Save(); } }
        finally
        {
            try { File.Delete(MessageFile(e)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Changed?.Invoke();
        }
    }

    public void Reschedule(OutboxEntry e, DateTime sendAt)
    {
        lock (_entries) { e.SendAt = sendAt; e.RetryAt = null; e.Attempts = 0; e.LastError = null; Save(); }
        Changed?.Invoke();
    }

    /// <summary>Sends what's due (or the given ones now). Returns what went; failures stay for a retry.</summary>
    public async Task<List<OutboxEntry>> SendDueAsync(IEnumerable<string>? now = null, CancellationToken ct = default)
    {
        var sent = new List<OutboxEntry>();
        if (!await _gate.WaitAsync(0, ct)) return sent;
        try
        {
            var time = DateTime.Now;
            List<OutboxEntry> due;
            lock (_entries)
                due = now is null ? _entries.Where(e => e.SendAt <= time && (e.RetryAt is null || e.RetryAt <= time)).ToList()
                                  : _entries.Where(e => now.Contains(e.Id)).ToList();
            foreach (var e in due)
            {
                try
                {
                    var account = accounts.Get(e.AccountId) ?? throw new InvalidOperationException("The account it was going from has been removed.");
                    var message = LoadMessage(e);
                    message.Date = DateTimeOffset.Now;
                    await actions.SendAsync(account, message, ct);
                    // It has gone: out of the queue before anything else, so no later problem can send it twice.
                    try { Remove(e); }
                    catch (Exception ex) { Error?.Invoke($"Send later: taking \"{e.Subject}\" off the list", ex); }
                    sent.Add(e);
                    if (e.ReplyToLocationId is long loc && index.GetRowByLocation(loc) is { } original)
                    {
                        try { await actions.SetFlagsAsync([original], MailFlags.Answered, true, ct); }
                        catch (Exception) { /* sent is what matters */ }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Error?.Invoke($"Send later: \"{e.Subject}\" (try {e.Attempts + 1})", ex);
                    lock (_entries)
                    {
                        e.Attempts++;
                        e.LastError = ex.Message;
                        // 5, 10, 20, 40 minutes… at most an hour between tries.
                        e.RetryAt = DateTime.Now.AddMinutes(Math.Min(60, 5 * Math.Pow(2, e.Attempts - 1)));
                        Save();
                    }
                    Changed?.Invoke();
                }
            }
        }
        finally { _gate.Release(); }
        return sent;
    }

    private static string MessageFile(OutboxEntry e) => Path.Combine(Dir, e.Id + ".eml");

    private static List<OutboxEntry> Load()
    {
        try { return File.Exists(ListFile) ? JsonSerializer.Deserialize<List<OutboxEntry>>(File.ReadAllText(ListFile)) ?? new() : new(); }
        catch (Exception)
        {
            // Keep the damaged list (and the .eml files) rather than overwriting it with an empty one.
            try { File.Move(ListFile, ListFile + $".bad-{DateTime.Now:yyyyMMddHHmmss}"); } catch (IOException) { }
            return new();
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Dir);
        var tmp = ListFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_entries, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, ListFile, true);
    }
}
