using MailKit;
using MailKit.Net.Imap;
using MimeKit;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Security;
using Saddlebag.Core.Storage;

namespace Saddlebag.Core.Sync;

/// <summary>One message that went from one folder to another, so it can be put back.</summary>
public sealed record MovedMessage(long MessageId, long FromFolderId, long ToFolderId, uint Uid, long LocationId);

/// <summary>
/// Changes that go back to the server: flags, move, delete, send, drafts.
/// The index is updated first so the UI responds instantly; the server follows.
/// </summary>
public sealed partial class MailActions
{
    private readonly AccountStore _accounts;
    private readonly CredentialStore _creds;
    private readonly BlobStore _blobs;
    private readonly MailIndex _index;

    public MailActions(AccountStore accounts, CredentialStore creds, BlobStore blobs, MailIndex index)
    {
        _accounts = accounts;
        _creds = creds;
        _blobs = blobs;
        _index = index;
    }

    public async Task SetFlagsAsync(IReadOnlyList<MessageRow> rows, MailFlags flag, bool on, CancellationToken ct = default)
    {
        // Queued before anything is shown as changed, so a sync in between can't undo it.
        var accounts = _index.QueueFlags(rows.Select(r => r.Id), flag, on);
        foreach (var r in rows)
        {
            _index.SetMessageFlags(r.Id, on ? flag : 0, on ? 0 : flag);
            r.Flags = on ? r.Flags | flag : r.Flags & ~flag;
        }
        foreach (var id in accounts)
        {
            try { await PushFlagsAsync(id, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Not lost: it stays queued and goes before the next sync.
                Problem?.Invoke($"Couldn't reach {_accounts.Get(id)}. The change is kept and will be sent when it answers", ex);
            }
        }
    }

    /// <summary>Accounts with no server to update (kept on this PC only): changes are local only.</summary>
    private bool IsLocalOnly(string accountId) => _accounts.Get(accountId)?.Kind != AccountKind.Imap;

    /// <summary>Returns what moved and where it is now (nothing for messages the server didn't give a new number for).</summary>
    public async Task<List<MovedMessage>> MoveAsync(IReadOnlyList<MessageRow> rows, FolderInfo dest, CancellationToken ct = default)
    {
        var moved = new List<MovedMessage>();
        foreach (var r in rows.Where(r => r.FolderId != dest.Id && r.AccountId == dest.AccountId && IsLocalOnly(r.AccountId)))
        {
            _index.MoveLocation(r.LocationId, dest.Id);
            moved.Add(new(r.Id, r.FolderId, dest.Id, 0, r.LocationId));
        }

        // A read mark still on its way belongs to the old copy: send it first.
        if (!IsLocalOnly(dest.AccountId)) await PushFlagsAsync(dest.AccountId, ct);

        foreach (var group in rows.Where(r => r.RemoteId is null && r.FolderId != dest.Id && !IsLocalOnly(r.AccountId)).GroupBy(r => r.FolderId))
        {
            var source = _index.GetFolder(group.Key);
            if (source is null || source.AccountId != dest.AccountId) continue;
            var account = _accounts.Get(source.AccountId)!;

            using var client = await ImapConnector.ConnectImapAsync(account, _creds, ct);
            var src = await client.GetFolderAsync(source.Path, ct);
            var dst = await client.GetFolderAsync(dest.Path, ct);
            await src.OpenAsync(FolderAccess.ReadWrite, ct);

            var list = group.ToList();
            var uids = list.Select(r => new UniqueId(r.Uid)).ToList();
            var map = await src.MoveToAsync(uids, dst, ct);

            _index.RemoveLocations(source.Id, list.Select(r => r.Uid));
            // With UIDPLUS we know the new UIDs, so the next sync doesn't re-download.
            if (map is not null)
            {
                for (int i = 0; i < map.Source.Count; i++)
                {
                    var row = list.FirstOrDefault(r => r.Uid == map.Source[i].Id);
                    if (row is null) continue;
                    var loc = _index.AddLocation(dest.Id, map.Destination[i].Id, null, row.Id, row.Flags);
                    moved.Add(new(row.Id, source.Id, dest.Id, map.Destination[i].Id, loc));
                }
            }
            await client.DisconnectAsync(true, ct);
        }
        return moved;
    }

    /// <summary>Moves to the account's Trash; deleting from Trash (or with no Trash) removes for good.</summary>
    /// <remarks>Returns what went to Trash (and so can be put back); messages removed for good aren't in it.</remarks>
    public async Task<List<MovedMessage>> DeleteAsync(IReadOnlyList<MessageRow> rows, CancellationToken ct = default)
    {
        var moved = new List<MovedMessage>();
        foreach (var group in rows.Where(r => IsLocalOnly(r.AccountId)).GroupBy(r => r.FolderId))
        {
            var folder = _index.GetFolder(group.Key);
            if (folder is null) continue;
            var trash = _index.FindFolderByRole(folder.AccountId, FolderRoles.Trash);
            foreach (var r in group)
            {
                if (trash is not null && trash.Id != folder.Id)
                {
                    _index.MoveLocation(r.LocationId, trash.Id);
                    moved.Add(new(r.Id, folder.Id, trash.Id, 0, r.LocationId));
                }
                else _index.RemoveLocation(r.LocationId); // the import log keeps it from coming back
            }
        }

        foreach (var group in rows.Where(r => r.RemoteId is null && !IsLocalOnly(r.AccountId)).GroupBy(r => r.FolderId))
        {
            var folder = _index.GetFolder(group.Key);
            if (folder is null) continue;
            var trash = _index.FindFolderByRole(folder.AccountId, FolderRoles.Trash);
            if (trash is not null && trash.Id != folder.Id)
            {
                moved.AddRange(await MoveAsync(group.ToList(), trash, ct));
                continue;
            }

            var account = _accounts.Get(folder.AccountId)!;
            var list = group.ToList();
            using var client = await ImapConnector.ConnectImapAsync(account, _creds, ct);
            var f = await client.GetFolderAsync(folder.Path, ct);
            await f.OpenAsync(FolderAccess.ReadWrite, ct);
            var uids = list.Select(r => new UniqueId(r.Uid)).ToList();
            await f.AddFlagsAsync(uids, MessageFlags.Deleted, true, ct);
            if (client.Capabilities.Contains(ImapCapability.UidPlus)) await f.ExpungeAsync(uids, ct);
            else await f.ExpungeAsync(ct);
            _index.RemoveLocations(folder.Id, list.Select(r => r.Uid)); // only once the server has done it
            await client.DisconnectAsync(true, ct);
        }
        _index.CollectGarbage(_blobs);
        return moved;
    }

    // --------------------------------------------------------------- folders

    /// <summary>Creates a folder at the top level (parent null) or inside another folder.</summary>
    public async Task CreateFolderAsync(AccountConfig account, FolderInfo? parent, string name, CancellationToken ct = default)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("The folder needs a name.");
        if (IsLocalOnly(account.Id))
        {
            var path = parent is null ? name : $"{parent.Path}/{name}";
            if (_index.FindFolder(account.Id, path) is not null) throw new InvalidOperationException($"There's already a folder called {name} there.");
            var id = _index.UpsertFolder(account.Id, path, name, "/", null, true);
            _index.SetFolderSyncState(id, 0, 0, "local");
            return;
        }

        using var client = await ImapConnector.ConnectImapAsync(account, _creds, ct);
        var container = parent is null ? client.GetFolder(client.PersonalNamespaces[0]) : await client.GetFolderAsync(parent.Path, ct);
        if (container.DirectorySeparator != '\0' && name.Contains(container.DirectorySeparator))
            throw new ArgumentException($"Folder names can't contain \"{container.DirectorySeparator}\".");
        var created = await container.CreateAsync(name, true, ct)
                      ?? throw new InvalidOperationException($"The server didn't create {name}.");
        await created.SubscribeAsync(ct);
        _index.UpsertFolder(account.Id, created.FullName, created.Name,
            created.DirectorySeparator == '\0' ? null : created.DirectorySeparator.ToString(), null, true);
        await client.DisconnectAsync(true, ct);
    }

    public async Task RenameFolderAsync(AccountConfig account, FolderInfo folder, string newName, CancellationToken ct = default)
    {
        newName = newName.Trim();
        if (newName.Length == 0 || newName == folder.Name) return;
        var delim = folder.Delimiter ?? "/";
        var parentPath = folder.ParentPath;
        var newPath = parentPath is null ? newName : parentPath + delim + newName;

        if (!IsLocalOnly(account.Id))
        {
            using var client = await ImapConnector.ConnectImapAsync(account, _creds, ct);
            var f = await client.GetFolderAsync(folder.Path, ct);
            var parent = f.ParentFolder ?? client.GetFolder(client.PersonalNamespaces[0]);
            await f.RenameAsync(parent, newName, ct);
            newPath = f.FullName;
            await client.DisconnectAsync(true, ct);
        }
        _index.RenameFolderTree(account.Id, folder.Path, newPath, newName, delim);
    }

    /// <summary>Moves a folder (with its sub-folders and mail) under another folder, or to the top level (null).</summary>
    public async Task MoveFolderAsync(AccountConfig account, FolderInfo folder, FolderInfo? newParent, CancellationToken ct = default)
    {
        if (newParent is not null && (newParent.Id == folder.Id || newParent.Path.StartsWith(folder.Path + (folder.Delimiter ?? "/"), StringComparison.Ordinal)))
            throw new InvalidOperationException("A folder can't go inside itself.");
        var delim = folder.Delimiter ?? "/";
        var newPath = newParent is null ? folder.Name : newParent.Path + delim + folder.Name;
        if (newPath == folder.Path) return;
        if (_index.FindFolder(account.Id, newPath) is not null)
            throw new InvalidOperationException($"There's already a folder called {folder.Name} there.");

        if (!IsLocalOnly(account.Id))
        {
            using var client = await ImapConnector.ConnectImapAsync(account, _creds, ct);
            var f = await client.GetFolderAsync(folder.Path, ct);
            var parent = newParent is null ? client.GetFolder(client.PersonalNamespaces[0]) : await client.GetFolderAsync(newParent.Path, ct);
            await f.RenameAsync(parent, folder.Name, ct);
            newPath = f.FullName;
            await client.DisconnectAsync(true, ct);
        }
        _index.RenameFolderTree(account.Id, folder.Path, newPath, folder.Name, delim);
    }

    /// <summary>Deletes a folder; its messages go to Trash first (or are removed if there is no Trash).</summary>
    public async Task DeleteFolderAsync(AccountConfig account, FolderInfo folder, CancellationToken ct = default)
    {
        var children = _index.GetFolders(account.Id).Where(f => f.ParentPath == folder.Path).ToList();
        if (children.Count > 0) throw new InvalidOperationException($"{folder.Name} has sub-folders. Delete or move those first.");

        var rows = _index.ListFolder(folder.Id);
        if (rows.Count > 0) await DeleteAsync(rows, ct); // to Trash, like deleting the messages yourself

        if (!IsLocalOnly(account.Id))
        {
            using var client = await ImapConnector.ConnectImapAsync(account, _creds, ct);
            var f = await client.GetFolderAsync(folder.Path, ct);
            try { await f.UnsubscribeAsync(ct); } catch (ImapCommandException) { }
            await f.DeleteAsync(ct);
            await client.DisconnectAsync(true, ct);
        }
        _index.DeleteFolder(folder.Id);
        _index.CollectGarbage(_blobs);
    }

    /// <summary>
    /// Sends, then files a copy in Sent (Gmail does that itself). An exception means it was NOT sent. Once the server
    /// has taken the message nothing throws any more, or it would look unsent and go out twice: a copy that can't be
    /// filed now is kept and filed before the next sync.
    /// </summary>
    /// <param name="collectAddresses">Add the recipients to the collected addresses (not for unsubscribe mails and the like).</param>
    public async Task SendAsync(AccountConfig account, MimeMessage message, CancellationToken ct = default, bool collectAddresses = true)
    {
        using (var smtp = await ImapConnector.ConnectSmtpAsync(account, _creds, ct))
        {
            await smtp.SendAsync(message, ct);
            try { await smtp.DisconnectAsync(true, ct); } catch (Exception) { /* it has the message */ }
        }

        try
        {
            if (collectAddresses)
            {
                var to = message.To.Mailboxes.Concat(message.Cc.Mailboxes).Concat(message.Bcc.Mailboxes).ToList();
                _index.CollectAddresses(to);
                _index.AddWrittenTo(to.Select(mb => mb.Address));
            }
        }
        catch (Exception ex) { Problem?.Invoke("Remembering the addresses you wrote to", ex); }

        // Gmail files a copy in Sent by itself; everyone else needs us to.
        if (account.IsGmail) return;
        var filed = false;
        try
        {
            if (_index.FindFolderByRole(account.Id, FolderRoles.Sent) is not { } sent) return;
            using var client = await ImapConnector.ConnectImapAsync(account, _creds, ct);
            await AppendAndIndexAsync(client, sent, message, MailFlags.Seen, ct);
            filed = true;
            await client.DisconnectAsync(true, ct);
        }
        catch (Exception ex)
        {
            if (filed) return;
            try
            {
                KeepSentCopy(account, message);
                Problem?.Invoke("Your message was sent. Its copy for the Sent folder will be filed when the server answers", ex);
            }
            catch (Exception keep) { Problem?.Invoke("Your message was sent, but its copy for the Sent folder couldn't be kept", keep); }
        }
    }

    /// <summary>Saves a draft to Drafts, replacing the previous version if given. Returns the new draft's row.</summary>
    public async Task<MessageRow?> SaveDraftAsync(AccountConfig account, MimeMessage message, MessageRow? previous, CancellationToken ct = default)
    {
        var drafts = _index.FindFolderByRole(account.Id, FolderRoles.Drafts)
                     ?? throw new InvalidOperationException($"{account} has no Drafts folder");
        using var client = await ImapConnector.ConnectImapAsync(account, _creds, ct);
        var row = await AppendAndIndexAsync(client, drafts, message, MailFlags.Seen | MailFlags.Draft, ct);
        if (previous is not null && previous.FolderId == drafts.Id)
            await ExpungeAsync(client, drafts, [previous.Uid], ct);
        await client.DisconnectAsync(true, ct);
        _index.CollectGarbage(_blobs);
        return row;
    }

    /// <summary>Removes a draft for good (after it has been sent).</summary>
    public async Task DeleteDraftAsync(MessageRow draft, CancellationToken ct = default)
    {
        var folder = _index.GetFolder(draft.FolderId);
        var account = folder is null ? null : _accounts.Get(folder.AccountId);
        if (folder is null || account is null) return;
        using var client = await ImapConnector.ConnectImapAsync(account, _creds, ct);
        await ExpungeAsync(client, folder, [draft.Uid], ct);
        await client.DisconnectAsync(true, ct);
        _index.CollectGarbage(_blobs);
    }

    private async Task ExpungeAsync(ImapClient client, FolderInfo info, IReadOnlyList<uint> uids, CancellationToken ct)
    {
        var folder = await client.GetFolderAsync(info.Path, ct);
        await folder.OpenAsync(FolderAccess.ReadWrite, ct);
        var list = uids.Select(u => new UniqueId(u)).ToList();
        await folder.AddFlagsAsync(list, MessageFlags.Deleted, true, ct);
        if (client.Capabilities.Contains(ImapCapability.UidPlus)) await folder.ExpungeAsync(list, ct);
        else await folder.ExpungeAsync(ct);
        await folder.CloseAsync(false, ct);
        _index.RemoveLocations(info.Id, uids);
    }

    /// <summary>APPENDs a message and, when the server tells us its UID, indexes it straight away.</summary>
    private async Task<MessageRow?> AppendAndIndexAsync(ImapClient client, FolderInfo info, MimeMessage message, MailFlags flags, CancellationToken ct)
    {
        var folder = await client.GetFolderAsync(info.Path, ct);
        await folder.OpenAsync(FolderAccess.ReadWrite, ct); // so UidValidity is known
        var uid = await folder.AppendAsync(message, ImapSyncer.ToImapFlags(flags), ct);
        var validity = folder.UidValidity;
        await folder.CloseAsync(false, ct);
        if (uid is not { } u || (info.UidValidity != 0 && validity != (uint)info.UidValidity))
            return null; // the next sync picks it up

        using var ms = new MemoryStream();
        await message.WriteToAsync(FormatOptions.Default, ms, ct);
        var raw = ms.ToArray();
        var hash = _blobs.Put(raw);
        var (_, locationId) = _index.AddMessage(hash, raw.Length, MessageParser.Parse(message), null, null, info.Id, u.Id, null, flags);
        return _index.GetRowByLocation(locationId);
    }

    public MimeMessage LoadMessage(MessageRow row) => MessageParser.Load(_blobs.Read(row.Blob));
}
