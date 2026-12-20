using System.Collections.Concurrent;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MimeKit;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Storage;

namespace Saddlebag.Core.Sync;

/// <summary>What couldn't reach the server straight away (flag changes, Sent copies), and putting moved mail back.</summary>
public sealed partial class MailActions
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _pushGates = new();

    /// <summary>Something that didn't work but isn't lost (for the log and the status bar). Fires on background threads.</summary>
    public Action<string, Exception>? Problem { get; set; }

    private static string SentCopiesDir => Path.Combine(AppPaths.DataRoot, "outbox", "sent-copies");

    /// <summary>Sends everything still waiting for this account. Run before each sync.</summary>
    public async Task FlushPendingAsync(string accountId, CancellationToken ct = default)
    {
        await PushFlagsAsync(accountId, ct);
        await FileSentCopiesAsync(accountId, ct);
    }

    /// <summary>Sends queued read/flag changes, one run at a time per account so they arrive in order.</summary>
    private async Task PushFlagsAsync(string accountId, CancellationToken ct)
    {
        var account = _accounts.Get(accountId);
        if (account is null || account.Kind != AccountKind.Imap) return;
        var gate = _pushGates.GetOrAdd(accountId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var pending = _index.PendingFlags(accountId);
            if (pending.Count == 0) return;

            // Gmail keeps flags on the message, not the copy: one copy of each message is enough.
            var work = account.IsGmail ? pending.GroupBy(p => (p.MessageId, p.Flag)).Select(g => g.First()).ToList() : pending;
            List<PendingFlag> AllCopies(IEnumerable<PendingFlag> some)
            {
                if (!account.IsGmail) return some.ToList();
                var keys = some.Select(p => (p.MessageId, p.Flag)).ToHashSet();
                return pending.Where(p => keys.Contains((p.MessageId, p.Flag))).ToList();
            }

            using var client = await ImapConnector.ConnectImapAsync(account, _creds, ct);
            foreach (var inFolder in work.GroupBy(p => p.FolderId))
            {
                if (_index.GetFolder(inFolder.Key) is not { } info) continue;
                try
                {
                    var folder = await client.GetFolderAsync(info.Path, ct);
                    await folder.OpenAsync(FolderAccess.ReadWrite, ct);
                    // Renumbered since the last sync: these numbers may mean other messages now. The sync starts that folder over.
                    if (info.UidValidity != 0 && folder.UidValidity != info.UidValidity) { await folder.CloseAsync(false, ct); continue; }
                    foreach (var same in inFolder.GroupBy(p => (p.Flag, p.On)))
                    {
                        var uids = same.Select(p => new UniqueId(p.Uid)).ToList();
                        var flag = ImapSyncer.ToImapFlags(same.Key.Flag);
                        if (same.Key.On) await folder.AddFlagsAsync(uids, flag, true, ct);
                        else await folder.RemoveFlagsAsync(uids, flag, true, ct);
                        _index.ClearPending(AllCopies(same));
                    }
                    await folder.CloseAsync(false, ct);
                }
                catch (Exception ex) when (ex is FolderNotFoundException or ImapCommandException)
                {
                    // The server said no (rather than not answering): don't hold up the other folders.
                    _index.FailPending(AllCopies(inFolder));
                    Problem?.Invoke($"{account} refused a change in {info.Name}", ex);
                }
            }
            await client.DisconnectAsync(true, ct);
        }
        finally { gate.Release(); }
    }

    // ------------------------------------------------------------ sent copies

    private static void KeepSentCopy(AccountConfig account, MimeMessage message)
    {
        Directory.CreateDirectory(SentCopiesDir);
        var path = Path.Combine(SentCopiesDir, $"{account.Id}.{Guid.NewGuid():N}.eml");
        message.WriteTo(path + ".tmp");
        File.Move(path + ".tmp", path);
    }

    private async Task FileSentCopiesAsync(string accountId, CancellationToken ct)
    {
        if (!Directory.Exists(SentCopiesDir)) return;
        var gate = _pushGates.GetOrAdd(accountId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var files = Directory.GetFiles(SentCopiesDir, accountId + ".*.eml");
            if (files.Length == 0 || _accounts.Get(accountId) is not { } account) return;
            if (_index.FindFolderByRole(accountId, FolderRoles.Sent) is not { } sent) return;

            using var client = await ImapConnector.ConnectImapAsync(account, _creds, ct);
            foreach (var file in files)
            {
                try
                {
                    var message = await MimeMessage.LoadAsync(file, ct);
                    // The first try may have got there even though the answer didn't come back.
                    var folder = await client.GetFolderAsync(sent.Path, ct);
                    await folder.OpenAsync(FolderAccess.ReadOnly, ct);
                    var there = !string.IsNullOrEmpty(message.MessageId)
                                && (await folder.SearchAsync(SearchQuery.HeaderContains("Message-Id", message.MessageId), ct)).Count > 0;
                    await folder.CloseAsync(false, ct);
                    if (!there) await AppendAndIndexAsync(client, sent, message, MailFlags.Seen, ct);
                    File.Delete(file);
                }
                catch (Exception ex) when (ex is FormatException or ImapCommandException or IOException && client.IsConnected)
                {
                    Problem?.Invoke($"Filing a sent copy in {sent.Name}", ex); // tried again next time
                }
            }
            await client.DisconnectAsync(true, ct);
        }
        finally { gate.Release(); }
    }

    // ------------------------------------------------------------------- undo

    /// <summary>
    /// Puts moved, archived or deleted messages back where they were. Returns how many went back
    /// (fewer than asked if some have been moved or removed since).
    /// </summary>
    public async Task<int> PutBackAsync(IReadOnlyList<MovedMessage> moved, CancellationToken ct = default)
    {
        var back = 0;
        foreach (var group in moved.GroupBy(m => (m.FromFolderId, m.ToFolderId)))
        {
            if (_index.GetFolder(group.Key.FromFolderId) is not { } home || _index.GetFolder(group.Key.ToFolderId) is not { } now) continue;
            var rows = new List<MessageRow>();
            foreach (var m in group)
                if (_index.GetLocations(m.MessageId).FirstOrDefault(l => l.FolderId == now.Id && (m.Uid == 0 ? l.LocationId == m.LocationId : l.Uid == m.Uid)) is { } row)
                    rows.Add(row);
            if (rows.Count == 0) continue;

            // Gmail's All Mail holds everything: going back to the inbox means adding the label, not leaving All Mail.
            if (now.Role == FolderRoles.All) back += await CopyAsync(rows, now, home, ct);
            else back += (await MoveAsync(rows, home, ct)).Count;
        }
        return back;
    }

    private async Task<int> CopyAsync(List<MessageRow> rows, FolderInfo from, FolderInfo to, CancellationToken ct)
    {
        if (_accounts.Get(from.AccountId) is not { } account) return 0;
        using var client = await ImapConnector.ConnectImapAsync(account, _creds, ct);
        var src = await client.GetFolderAsync(from.Path, ct);
        var dst = await client.GetFolderAsync(to.Path, ct);
        await src.OpenAsync(FolderAccess.ReadWrite, ct);
        var map = await src.CopyToAsync(rows.Select(r => new UniqueId(r.Uid)).ToList(), dst, ct);
        for (var i = 0; map is not null && i < map.Source.Count; i++)
            if (rows.FirstOrDefault(r => r.Uid == map.Source[i].Id) is { } row)
                _index.AddLocation(to.Id, map.Destination[i].Id, null, row.Id, row.Flags);
        await client.DisconnectAsync(true, ct);
        return rows.Count;
    }
}
