using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Security;
using Saddlebag.Core.Storage;

namespace Saddlebag.Core.Sync;

public sealed record SyncProgress(string AccountId, string Folder, int Done, int Total, string? Message = null);

public sealed record SyncResult(int NewMessages, int Removed, IReadOnlyList<long> NewInboxLocationIds);

/// <summary>
/// One-way-plus-flags IMAP sync for one account: mirrors folders, downloads new messages
/// (newest first, BODY.PEEK so nothing gets marked read), drops ones deleted on the server,
/// and refreshes flags (CONDSTORE when the server has it).
/// </summary>
public sealed class ImapSyncer
{
    private const int BatchSize = 40;

    private readonly AccountConfig _account;
    private readonly CredentialStore _creds;
    private readonly BlobStore _blobs;
    private readonly MailIndex _index;

    /// <summary>A folder that was skipped because of an error (for the log).</summary>
    public Action<string, Exception>? Error { get; set; }

    /// <summary>For testing: cap downloads per folder per run (0 = no cap).</summary>
    public int MaxNewPerFolder { get; set; }

    /// <summary>Only sync these folder paths (null = all).</summary>
    public IReadOnlyCollection<string>? OnlyFolders { get; set; }

    public ImapSyncer(AccountConfig account, CredentialStore creds, BlobStore blobs, MailIndex index)
    {
        _account = account;
        _creds = creds;
        _blobs = blobs;
        _index = index;
    }

    public async Task<SyncResult> SyncAsync(IProgress<SyncProgress>? progress, CancellationToken ct)
    {
        using var client = await ImapConnector.ConnectImapAsync(_account, _creds, ct);
        Quota = await ReadQuotaAsync(client, ct);
        var folders = await SyncFolderListAsync(client, ct);

        int added = 0, removed = 0;
        var newInbox = new List<long>();

        var ordered = folders
            .Where(f => f.Local.Selectable)
            .Where(f => OnlyFolders is null || OnlyFolders.Contains(f.Local.Path))
            .OrderBy(f => FolderRoles.Rank(f.Local.Role))
            .ThenBy(f => f.Local.Path, StringComparer.OrdinalIgnoreCase);

        foreach (var (remote, local) in ordered)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var r = await SyncFolderAsync((ImapFolder)remote, local, progress, ct);
                added += r.Added;
                removed += r.Removed;
                // Only mail that arrived since the last sync counts as new (not a first full download).
                if (local.Role == FolderRoles.Inbox && local.UidValidity != 0) newInbox.AddRange(r.NewLocationIds);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && client.IsConnected)
            {
                progress?.Report(new(_account.Id, local.Path, 0, 0, $"Skipped {local.Path}: {ex.Message}"));
                Error?.Invoke($"Skipped folder {local.Path}", ex);
            }
        }

        await client.DisconnectAsync(true, ct);
        return new SyncResult(added, removed, newInbox);
    }

    /// <summary>How full the mailbox is, read during the last full sync (null: the server doesn't say).</summary>
    public MailboxQuota? Quota { get; private set; }

    private async Task<MailboxQuota?> ReadQuotaAsync(ImapClient client, CancellationToken ct)
    {
        if (!client.Capabilities.Contains(ImapCapability.Quota)) return null;
        try
        {
            var q = await client.Inbox.GetQuotaAsync(ct);
            return MailboxQuota.FromKilobytes((long?)q.CurrentStorageSize, (long?)q.StorageLimit);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && client.IsConnected)
        {
            Error?.Invoke("Mailbox size", ex);
            return null;
        }
    }

    /// <summary>Sync only the given folder (used after IDLE says something changed).</summary>
    public async Task<SyncResult> SyncOneAsync(string path, IProgress<SyncProgress>? progress, CancellationToken ct)
    {
        using var client = await ImapConnector.ConnectImapAsync(_account, _creds, ct);
        var local = _index.FindFolder(_account.Id, path);
        if (local is null)
        {
            await client.DisconnectAsync(true, ct);
            return await SyncAsync(progress, ct);
        }
        var remote = (ImapFolder)await client.GetFolderAsync(path, ct);
        var r = await SyncFolderAsync(remote, local, progress, ct);
        await client.DisconnectAsync(true, ct);
        return new SyncResult(r.Added, r.Removed, local.Role == FolderRoles.Inbox && local.UidValidity != 0 ? r.NewLocationIds : []);
    }

    private async Task<List<(IMailFolder Remote, FolderInfo Local)>> SyncFolderListAsync(ImapClient client, CancellationToken ct)
    {
        var remote = new List<IMailFolder> { client.Inbox };
        foreach (var ns in client.PersonalNamespaces)
            remote.AddRange(await client.GetFoldersAsync(ns, StatusItems.None, false, ct));

        var result = new List<(IMailFolder, FolderInfo)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in remote)
        {
            if (f.Attributes.HasFlag(FolderAttributes.NonExistent)) continue;
            if (!seen.Add(f.FullName)) continue;

            var role = RoleOf(f);
            var selectable = !f.Attributes.HasFlag(FolderAttributes.NoSelect);
            var name = f == client.Inbox ? "Inbox" : f.Name;
            var id = _index.UpsertFolder(_account.Id, f.FullName, name, f.DirectorySeparator == '\0' ? null : f.DirectorySeparator.ToString(), role, selectable);
            result.Add((f, _index.GetFolder(id)!));
        }

        // Folders deleted on the server
        foreach (var local in _index.GetFolders(_account.Id))
            if (!seen.Contains(local.Path) && local.SyncState != "local")
                _index.DeleteFolder(local.Id);

        return result;
    }

    private string? RoleOf(IMailFolder f)
    {
        if (f.Attributes.HasFlag(FolderAttributes.Inbox) || f.FullName.Equals("INBOX", StringComparison.OrdinalIgnoreCase)) return FolderRoles.Inbox;
        if (f.Attributes.HasFlag(FolderAttributes.Sent)) return FolderRoles.Sent;
        if (f.Attributes.HasFlag(FolderAttributes.Drafts)) return FolderRoles.Drafts;
        if (f.Attributes.HasFlag(FolderAttributes.Trash)) return FolderRoles.Trash;
        if (f.Attributes.HasFlag(FolderAttributes.Junk)) return FolderRoles.Junk;
        if (f.Attributes.HasFlag(FolderAttributes.Archive)) return FolderRoles.Archive;
        if (f.Attributes.HasFlag(FolderAttributes.All)) return FolderRoles.All;
        if (f.Attributes.HasFlag(FolderAttributes.Flagged)) return FolderRoles.Flagged;
        if (f.Attributes.HasFlag(FolderAttributes.Important)) return FolderRoles.Important;

        // Servers without SPECIAL-USE: guess from common names (top level only).
        if (f.ParentFolder is not null && !string.IsNullOrEmpty(f.ParentFolder.FullName) &&
            !f.ParentFolder.FullName.Equals("INBOX", StringComparison.OrdinalIgnoreCase)) return null;
        return f.Name.ToLowerInvariant() switch
        {
            "sent" or "sent items" or "sent messages" or "sent mail" => FolderRoles.Sent,
            "drafts" or "draft" => FolderRoles.Drafts,
            "trash" or "deleted" or "deleted items" or "deleted messages" or "bin" => FolderRoles.Trash,
            "junk" or "spam" or "junk e-mail" or "junk email" => FolderRoles.Junk,
            "archive" or "archives" => FolderRoles.Archive,
            _ => null,
        };
    }

    private sealed record FolderResult(int Added, int Removed, List<long> NewLocationIds);

    private async Task<FolderResult> SyncFolderAsync(ImapFolder folder, FolderInfo local, IProgress<SyncProgress>? progress, CancellationToken ct)
    {
        await folder.OpenAsync(FolderAccess.ReadOnly, ct);
        try
        {
            if (local.UidValidity != 0 && local.UidValidity != folder.UidValidity)
                _index.ClearFolder(local.Id); // server renumbered the folder: start over (blobs are kept)

            var known = _index.GetFolderUids(local.Id);
            var serverUids = folder.Count == 0 ? [] : await folder.SearchAsync(SearchQuery.All, ct);
            var serverSet = new HashSet<uint>(serverUids.Select(u => u.Id));

            // 1. gone from the server
            var gone = known.Keys.Where(u => !serverSet.Contains(u)).ToList();
            if (gone.Count > 0) _index.RemoveLocations(local.Id, gone);

            // 2. flag changes on messages we already have
            var existing = serverUids.Where(u => known.ContainsKey(u.Id)).ToList();
            if (existing.Count > 0)
            {
                var useModSeq = folder.Supports(FolderFeature.ModSequences) && local.HighestModSeq > 0
                                && local.UidValidity == folder.UidValidity;
                if (!useModSeq || folder.HighestModSeq != local.HighestModSeq)
                {
                    var summaries = useModSeq
                        ? await folder.FetchAsync(existing, local.HighestModSeq, MessageSummaryItems.UniqueId | MessageSummaryItems.Flags, ct)
                        : await folder.FetchAsync(existing, MessageSummaryItems.UniqueId | MessageSummaryItems.Flags, ct);
                    var updates = new List<(uint, MailFlags)>();
                    foreach (var s in summaries)
                    {
                        var flags = ToMailFlags(s.Flags);
                        if (known.TryGetValue(s.UniqueId.Id, out var k) && k.Flags != flags) updates.Add((s.UniqueId.Id, flags));
                    }
                    if (updates.Count > 0) _index.SetFlags(local.Id, updates);
                }
            }

            // 3. new messages, newest first
            var fresh = serverUids.Where(u => !known.ContainsKey(u.Id)).OrderByDescending(u => u.Id).ToList();
            if (MaxNewPerFolder > 0 && fresh.Count > MaxNewPerFolder) fresh = fresh.Take(MaxNewPerFolder).ToList();

            var newLocations = new List<long>();
            int done = 0;
            if (fresh.Count > 0) progress?.Report(new(_account.Id, local.Path, 0, fresh.Count));

            var items = MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.Size | MessageSummaryItems.InternalDate;
            if (_account.IsGmail) items |= MessageSummaryItems.GMailMessageId | MessageSummaryItems.GMailThreadId;

            foreach (var chunk in fresh.Chunk(BatchSize * 5))
            {
                ct.ThrowIfCancellationRequested();
                var summaries = (await folder.FetchAsync(chunk, items, ct)).ToDictionary(s => s.UniqueId.Id);
                var toDownload = new List<UniqueId>();

                foreach (var uid in chunk)
                {
                    if (!summaries.TryGetValue(uid.Id, out var s)) continue; // expunged meanwhile
                    // Gmail: same message under another label is already stored - just link it.
                    if (s.GMailMessageId is ulong gm && _index.FindMessageByGmailId(gm) is long existingId)
                    {
                        _index.AddLocation(local.Id, uid.Id, null, existingId, ToMailFlags(s.Flags));
                        done++;
                    }
                    else toDownload.Add(uid);
                }

                foreach (var batch in toDownload.Chunk(BatchSize))
                {
                    await folder.GetStreamsAsync(batch, async (f, index, uid, stream, token) =>
                    {
                        using var ms = new MemoryStream();
                        await stream.CopyToAsync(ms, token);
                        var raw = ms.ToArray();
                        var s = summaries[uid.Id];
                        var locId = Store(raw, s, local.Id, uid.Id);
                        if (locId > 0) newLocations.Add(locId);
                    }, ct);
                    done += batch.Length;
                    progress?.Report(new(_account.Id, local.Path, done, fresh.Count));
                }
            }

            _index.SetFolderSyncState(local.Id, folder.UidValidity,
                folder.Supports(FolderFeature.ModSequences) ? folder.HighestModSeq : 0);

            return new FolderResult(newLocations.Count, gone.Count, newLocations);
        }
        finally
        {
            if (folder.IsOpen) await folder.CloseAsync(false, ct);
        }
    }

    private long Store(byte[] raw, IMessageSummary s, long folderId, uint uid)
    {
        ParsedMessage parsed;
        try
        {
            parsed = MessageParser.Parse(raw, s.InternalDate);
        }
        catch (Exception)
        {
            parsed = new ParsedMessage { Subject = "(unreadable message)", Date = DateTimeOffset.Now };
        }

        var hash = _blobs.Put(raw);
        return _index.AddMessage(hash, raw.Length, parsed, s.GMailMessageId, s.GMailThreadId,
                                 folderId, uid, null, ToMailFlags(s.Flags)).LocationId;
    }

    public static MailFlags ToMailFlags(MessageFlags? f)
    {
        var v = f ?? MessageFlags.None;
        var r = MailFlags.None;
        if (v.HasFlag(MessageFlags.Seen)) r |= MailFlags.Seen;
        if (v.HasFlag(MessageFlags.Answered)) r |= MailFlags.Answered;
        if (v.HasFlag(MessageFlags.Flagged)) r |= MailFlags.Flagged;
        if (v.HasFlag(MessageFlags.Deleted)) r |= MailFlags.Deleted;
        if (v.HasFlag(MessageFlags.Draft)) r |= MailFlags.Draft;
        return r;
    }

    public static MessageFlags ToImapFlags(MailFlags f)
    {
        var r = MessageFlags.None;
        if (f.HasFlag(MailFlags.Seen)) r |= MessageFlags.Seen;
        if (f.HasFlag(MailFlags.Answered)) r |= MessageFlags.Answered;
        if (f.HasFlag(MailFlags.Flagged)) r |= MessageFlags.Flagged;
        if (f.HasFlag(MailFlags.Deleted)) r |= MessageFlags.Deleted;
        if (f.HasFlag(MailFlags.Draft)) r |= MessageFlags.Draft;
        return r;
    }
}
