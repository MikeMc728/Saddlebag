using System.Text.Json;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Storage;

namespace Saddlebag.Core.Sync;

/// <summary>A message put away until later: it sits in the account's "Snoozed" folder until then.</summary>
public sealed class SnoozeEntry
{
    public string AccountId { get; set; } = "";
    /// <summary>The message's id in the index (stays the same when it moves between folders).</summary>
    public long MessageId { get; set; }
    /// <summary>Folder it goes back to.</summary>
    public long ReturnFolderId { get; set; }
    public DateTime WakeAt { get; set; }
    public string Subject { get; set; } = "";
}

/// <summary>
/// Snooze: moves messages to a "Snoozed" folder (on the server, so other mail apps see it gone too) and
/// moves them back, unread, when the time comes. The wake-up list is kept in snoozes.json.
/// </summary>
public sealed class SnoozeService(MailIndex index, MailActions actions, AccountStore accounts)
{
    public const string FolderName = "Snoozed";
    private static string FilePath => Path.Combine(AppPaths.DataRoot, "snoozes.json");
    private readonly SemaphoreSlim _gate = new(1, 1);
    /// <summary>Problems worth logging (the app's log lives outside Core).</summary>
    public Action<string, Exception>? Error { get; set; }
    private List<SnoozeEntry> _entries = Load(out _loadError);
    private static Exception? _loadError;
    /// <summary>snoozes.json couldn't be read at start (the app logs it).</summary>
    public Exception? LoadError => _loadError;

    public IReadOnlyList<SnoozeEntry> Entries => _entries;

    public SnoozeEntry? Find(long messageId) => _entries.FirstOrDefault(e => e.MessageId == messageId);

    /// <summary>The account's Snoozed folder, if it has one yet.</summary>
    public FolderInfo? SnoozedFolder(string accountId) =>
        index.GetFolders(accountId).FirstOrDefault(f => f.Name.Equals(FolderName, StringComparison.OrdinalIgnoreCase) && f.Selectable);

    public async Task SnoozeAsync(IReadOnlyList<MessageRow> rows, DateTime until, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            foreach (var group in rows.GroupBy(r => r.AccountId))
            {
                var account = accounts.Get(group.Key) ?? throw new InvalidOperationException("That message's account no longer exists.");
                var folder = SnoozedFolder(account.Id);
                if (folder is null)
                {
                    await actions.CreateFolderAsync(account, null, FolderName, ct);
                    folder = SnoozedFolder(account.Id) ?? throw new InvalidOperationException("Couldn't make the Snoozed folder.");
                }
                var toMove = group.Where(r => r.FolderId != folder.Id).ToList();
                foreach (var r in group)
                {
                    _entries.RemoveAll(e => e.MessageId == r.Id);
                    _entries.Add(new SnoozeEntry
                    {
                        AccountId = account.Id, MessageId = r.Id, WakeAt = until, Subject = r.Subject ?? "",
                        // Snoozing again from the Snoozed folder keeps the original way home.
                        ReturnFolderId = r.FolderId == folder.Id ? Find(r.Id)?.ReturnFolderId ?? InboxOf(account.Id) : r.FolderId,
                    });
                }
                Save();
                if (toMove.Count > 0) await actions.MoveAsync(toMove, folder, ct);
            }
        }
        finally { _gate.Release(); }
    }

    /// <summary>Brings due messages back (or the given ones now). Returns what came back.</summary>
    public async Task<List<SnoozeEntry>> WakeAsync(IEnumerable<long>? messageIds = null, CancellationToken ct = default)
    {
        var woken = new List<SnoozeEntry>();
        if (!await _gate.WaitAsync(0, ct)) return woken; // a snooze or wake is already running
        try
        {
            var now = DateTime.Now;
            var due = messageIds is null ? _entries.Where(e => e.WakeAt <= now).ToList()
                                         : _entries.Where(e => messageIds.Contains(e.MessageId)).ToList();
            foreach (var e in due)
            {
                try
                {
                    var dest = index.GetFolder(e.ReturnFolderId) ?? index.GetFolder(InboxOf(e.AccountId));
                    var snoozed = SnoozedFolder(e.AccountId);
                    var here = index.GetLocations(e.MessageId).FirstOrDefault(l => snoozed is not null && l.FolderId == snoozed.Id);
                    if (here is not null && dest is not null)
                    {
                        await actions.MoveAsync([here], dest, ct);
                        // Unread again, wherever it landed.
                        var back = index.GetLocations(e.MessageId).Where(l => l.FolderId == dest.Id).ToList();
                        if (back.Count > 0) await actions.SetFlagsAsync(back, MailFlags.Seen, false, ct);
                    }
                    // Moved or deleted elsewhere in the meantime: nothing to bring back, just forget it.
                    _entries.Remove(e);
                    woken.Add(e);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Error?.Invoke($"Waking snoozed message {e.MessageId}", ex);
                    // Offline or the server said no: try again next time round.
                }
            }
            if (woken.Count > 0) Save();
        }
        finally { _gate.Release(); }
        return woken;
    }

    private long InboxOf(string accountId) => index.FindFolderByRole(accountId, FolderRoles.Inbox)?.Id ?? 0;

    private static List<SnoozeEntry> Load(out Exception? error)
    {
        error = null;
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<List<SnoozeEntry>>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch (Exception ex) { error = ex; return new(); }
    }

    private void Save()
    {
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_entries, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, FilePath, true);
    }
}
