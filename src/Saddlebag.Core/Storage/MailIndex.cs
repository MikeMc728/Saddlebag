using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MimeKit;

namespace Saddlebag.Core.Storage;

/// <summary>
/// The SQLite index: folders, where each stored message lives (folder + server id),
/// flags, sync state, full-text search and contacts. Everything here can be rebuilt
/// from the .eml files plus the servers, so it is a cache, not the source of truth.
/// </summary>
public sealed partial class MailIndex
{
    private const int SchemaVersion = 1;
    private readonly string _connectionString;

    public MailIndex(string? path = null)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path ?? AppPaths.IndexDb,
            ForeignKeys = true,
            DefaultTimeout = 30,
            Pooling = true,
        }.ToString();
        CreateSchema();
    }

    internal SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        return c;
    }

    private void CreateSchema()
    {
        using var c = Open();
        Exec(c, "PRAGMA journal_mode=WAL;");
        Exec(c, "PRAGMA synchronous=NORMAL;");
        Exec(c, """
            CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT);

            CREATE TABLE IF NOT EXISTS folders(
              id INTEGER PRIMARY KEY,
              account_id TEXT NOT NULL,
              path TEXT NOT NULL,
              name TEXT NOT NULL,
              delimiter TEXT,
              role TEXT,
              selectable INTEGER NOT NULL DEFAULT 1,
              uidvalidity INTEGER NOT NULL DEFAULT 0,
              highest_modseq INTEGER NOT NULL DEFAULT 0,
              sync_state TEXT,
              last_sync TEXT,
              UNIQUE(account_id, path));

            CREATE TABLE IF NOT EXISTS messages(
              id INTEGER PRIMARY KEY,
              blob TEXT NOT NULL UNIQUE,
              message_id TEXT,
              gm_msgid INTEGER,
              gm_thrid INTEGER,
              subject TEXT NOT NULL DEFAULT '',
              from_name TEXT NOT NULL DEFAULT '',
              from_addr TEXT NOT NULL DEFAULT '',
              to_text TEXT NOT NULL DEFAULT '',
              cc_text TEXT NOT NULL DEFAULT '',
              date INTEGER NOT NULL,
              size INTEGER NOT NULL DEFAULT 0,
              has_attach INTEGER NOT NULL DEFAULT 0,
              preview TEXT NOT NULL DEFAULT '',
              in_reply_to TEXT,
              refs TEXT NOT NULL DEFAULT '',
              thread_key TEXT NOT NULL DEFAULT '');
            CREATE INDEX IF NOT EXISTS ix_messages_msgid ON messages(message_id);
            CREATE INDEX IF NOT EXISTS ix_messages_gm ON messages(gm_msgid);
            CREATE INDEX IF NOT EXISTS ix_messages_thread ON messages(thread_key);

            -- One row per copy on a server: IMAP folder+UID (or an id from an import).
            CREATE TABLE IF NOT EXISTS locations(
              id INTEGER PRIMARY KEY,
              folder_id INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE,
              uid INTEGER,
              remote_id TEXT,
              message_id INTEGER NOT NULL REFERENCES messages(id),
              flags INTEGER NOT NULL DEFAULT 0);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_locations_uid ON locations(folder_id, uid) WHERE uid IS NOT NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS ux_locations_remote ON locations(folder_id, remote_id) WHERE remote_id IS NOT NULL;
            CREATE INDEX IF NOT EXISTS ix_locations_msg ON locations(message_id);

            CREATE VIRTUAL TABLE IF NOT EXISTS messages_fts USING fts5(
              subject, sender, recipients, body, tokenize='unicode61 remove_diacritics 2');

            CREATE TABLE IF NOT EXISTS contacts(
              id INTEGER PRIMARY KEY,
              book TEXT NOT NULL,
              display_name TEXT NOT NULL DEFAULT '',
              first_name TEXT NOT NULL DEFAULT '',
              last_name TEXT NOT NULL DEFAULT '',
              nickname TEXT NOT NULL DEFAULT '',
              emails TEXT NOT NULL DEFAULT '[]',
              phones TEXT NOT NULL DEFAULT '[]',
              organization TEXT NOT NULL DEFAULT '',
              notes TEXT NOT NULL DEFAULT '',
              source_uid TEXT,
              updated TEXT);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_contacts_src ON contacts(book, source_uid) WHERE source_uid IS NOT NULL;

            CREATE TABLE IF NOT EXISTS contact_emails(
              contact_id INTEGER NOT NULL REFERENCES contacts(id) ON DELETE CASCADE,
              email TEXT NOT NULL COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS ix_contact_emails ON contact_emails(email);

            -- Everything imported from files (.eml imports), so a later export of the same
            -- mailbox doesn't bring back messages you deleted here.
            CREATE TABLE IF NOT EXISTS import_log(
              account_id TEXT NOT NULL,
              key TEXT NOT NULL,
              imported TEXT NOT NULL,
              PRIMARY KEY(account_id, key));

            CREATE TABLE IF NOT EXISTS collected(
              email TEXT PRIMARY KEY COLLATE NOCASE,
              name TEXT NOT NULL DEFAULT '',
              uses INTEGER NOT NULL DEFAULT 1,
              last_used TEXT);
            """);
        Exec(c, $"INSERT OR IGNORE INTO meta(key, value) VALUES('schema', '{SchemaVersion}');");
        CreatePendingSchema(c);
        CreateBounceSchema(c);
        CreateContactSyncSchema(c);
    }

    // ---------------------------------------------------------------- folders

    public long UpsertFolder(string accountId, string path, string name, string? delimiter, string? role, bool selectable)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO folders(account_id, path, name, delimiter, role, selectable)
            VALUES($a, $p, $n, $d, $r, $s)
            ON CONFLICT(account_id, path) DO UPDATE SET name=$n, delimiter=$d, role=$r, selectable=$s
            RETURNING id;
            """;
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$p", path);
        cmd.Parameters.AddWithValue("$n", name);
        cmd.Parameters.AddWithValue("$d", (object?)delimiter ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$r", (object?)role ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$s", selectable ? 1 : 0);
        return (long)cmd.ExecuteScalar()!;
    }

    public List<FolderInfo> GetFolders(string? accountId = null)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, account_id, path, name, delimiter, role, selectable, uidvalidity, highest_modseq, sync_state FROM folders"
                          + (accountId is null ? "" : " WHERE account_id=$a");
        if (accountId is not null) cmd.Parameters.AddWithValue("$a", accountId);
        var list = new List<FolderInfo>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(ReadFolder(r));
        return list;
    }

    public FolderInfo? GetFolder(long id) =>
        QueryFolder("SELECT id, account_id, path, name, delimiter, role, selectable, uidvalidity, highest_modseq, sync_state FROM folders WHERE id=$x", id);

    public FolderInfo? FindFolder(string accountId, string path)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, account_id, path, name, delimiter, role, selectable, uidvalidity, highest_modseq, sync_state FROM folders WHERE account_id=$a AND path=$p";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$p", path);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadFolder(r) : null;
    }

    public FolderInfo? FindFolderByRole(string accountId, string role) =>
        GetFolders(accountId).FirstOrDefault(f => f.Role == role && f.Selectable);

    private FolderInfo? QueryFolder(string sql, long id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$x", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadFolder(r) : null;
    }

    private static FolderInfo ReadFolder(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        AccountId = r.GetString(1),
        Path = r.GetString(2),
        Name = r.GetString(3),
        Delimiter = r.IsDBNull(4) ? null : r.GetString(4),
        Role = r.IsDBNull(5) ? null : r.GetString(5),
        Selectable = r.GetInt64(6) != 0,
        UidValidity = r.GetInt64(7),
        HighestModSeq = (ulong)r.GetInt64(8),
        SyncState = r.IsDBNull(9) ? null : r.GetString(9),
    };

    public void SetFolderSyncState(long folderId, long uidValidity, ulong highestModSeq, string? syncState = null)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE folders SET uidvalidity=$v, highest_modseq=$m, sync_state=COALESCE($s, sync_state), last_sync=$t WHERE id=$id";
        cmd.Parameters.AddWithValue("$v", uidValidity);
        cmd.Parameters.AddWithValue("$m", (long)highestModSeq);
        cmd.Parameters.AddWithValue("$s", (object?)syncState ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", DateTimeOffset.Now.ToString("O"));
        cmd.Parameters.AddWithValue("$id", folderId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>After a rename on the server: move the folder and its sub-folders to the new path, keeping their mail.</summary>
    public void RenameFolderTree(string accountId, string oldPath, string newPath, string newName, string delimiter)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        Exec(c, "UPDATE folders SET path=$np, name=$nn WHERE account_id=$a AND path=$op",
            ("$np", newPath), ("$nn", newName), ("$a", accountId), ("$op", oldPath));
        Exec(c, "UPDATE folders SET path = $np || substr(path, length($op) + 1) WHERE account_id=$a AND path LIKE $like ESCAPE '\\'",
            ("$np", newPath), ("$op", oldPath), ("$a", accountId), ("$like", oldPath.Replace("%", "\\%").Replace("_", "\\_") + delimiter + "%"));
        tx.Commit();
    }

    public void DeleteFolder(long folderId)
    {
        using var c = Open();
        Exec(c, "DELETE FROM folders WHERE id=$id", ("$id", folderId));
    }

    public void ClearFolder(long folderId)
    {
        using var c = Open();
        Exec(c, "DELETE FROM locations WHERE folder_id=$id", ("$id", folderId));
    }

    public void DeleteAccountData(string accountId)
    {
        using var c = Open();
        Exec(c, "DELETE FROM folders WHERE account_id=$a", ("$a", accountId));
        Exec(c, "DELETE FROM import_log WHERE account_id=$a", ("$a", accountId));
    }

    // ------------------------------------------------------------ import log

    public HashSet<string> ImportedKeys(string accountId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT key FROM import_log WHERE account_id=$a";
        cmd.Parameters.AddWithValue("$a", accountId);
        var set = new HashSet<string>(StringComparer.Ordinal);
        using var r = cmd.ExecuteReader();
        while (r.Read()) set.Add(r.GetString(0));
        return set;
    }

    public void LogImported(string accountId, string key)
    {
        using var c = Open();
        Exec(c, "INSERT OR IGNORE INTO import_log(account_id, key, imported) VALUES($a, $k, $t)",
            ("$a", accountId), ("$k", key), ("$t", DateTimeOffset.Now.ToString("O")));
    }

    /// <summary>
    /// Fixes dates of messages that had no Date header and were given the import time:
    /// uses the newest Received line, or a known date for that message (e.g. from an import).
    /// Returns how many changed.
    /// </summary>
    public int RepairMissingDates(BlobStore blobs, IReadOnlyDictionary<string, DateTimeOffset> knownDates, IProgress<string>? progress = null)
    {
        var todo = new List<(long Id, string Blob, long Date, string? RemoteId)>();
        using (var c = Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """
                SELECT m.id, m.blob, m.date,
                       (SELECT l.remote_id FROM locations l WHERE l.message_id = m.id AND l.remote_id IS NOT NULL LIMIT 1)
                FROM messages m
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read()) todo.Add((r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.IsDBNull(3) ? null : r.GetString(3)));
        }

        var changes = new List<(long Id, long Date)>();
        int checkedCount = 0;
        foreach (var (id, blob, stored, remoteId) in todo)
        {
            if (++checkedCount % 2000 == 0) progress?.Report($"checked {checkedCount:N0} of {todo.Count:N0}");
            HeaderList headers;
            try
            {
                using var s = blobs.Open(blob);
                headers = HeaderList.Load(s);
            }
            catch (Exception ex) when (ex is IOException or FormatException) { continue; }
            if (MessageParser.HasOwnDate(headers)) continue;

            DateTimeOffset? known = remoteId is not null && knownDates.TryGetValue(remoteId, out var kd) ? kd : null;
            var best = MessageParser.BestDate(headers, known ?? DateTimeOffset.FromUnixTimeMilliseconds(stored));
            var ms = best.ToUnixTimeMilliseconds();
            if (Math.Abs(ms - stored) > 60_000) changes.Add((id, ms));
        }

        using (var c = Open())
        using (var tx = c.BeginTransaction())
        {
            foreach (var (id, date) in changes)
                Exec(c, "UPDATE messages SET date=$d WHERE id=$id", ("$d", date), ("$id", id));
            tx.Commit();
        }
        return changes.Count;
    }

    /// <summary>Where a message with this remote id (e.g. from an import) currently lives in the account.</summary>
    public Dictionary<string, (long LocationId, long FolderId)> RemoteLocations(string accountId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT l.remote_id, l.id, l.folder_id FROM locations l JOIN folders f ON f.id = l.folder_id
            WHERE f.account_id = $a AND l.remote_id IS NOT NULL
            """;
        cmd.Parameters.AddWithValue("$a", accountId);
        var map = new Dictionary<string, (long, long)>(StringComparer.Ordinal);
        using var r = cmd.ExecuteReader();
        while (r.Read()) map[r.GetString(0)] = (r.GetInt64(1), r.GetInt64(2));
        return map;
    }

    /// <summary>Moves a copy that only exists locally (no server) to another folder.</summary>
    public void MoveLocation(long locationId, long newFolderId)
    {
        using var c = Open();
        Exec(c, "UPDATE OR REPLACE locations SET folder_id=$f WHERE id=$id", ("$f", newFolderId), ("$id", locationId));
    }

    // -------------------------------------------------------------- locations

    public Dictionary<uint, (long MessageId, MailFlags Flags)> GetFolderUids(long folderId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT uid, message_id, flags FROM locations WHERE folder_id=$f AND uid IS NOT NULL";
        cmd.Parameters.AddWithValue("$f", folderId);
        var map = new Dictionary<uint, (long, MailFlags)>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) map[(uint)r.GetInt64(0)] = (r.GetInt64(1), (MailFlags)r.GetInt32(2));
        return map;
    }

    public Dictionary<string, (long MessageId, MailFlags Flags)> GetFolderRemoteIds(long folderId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT remote_id, message_id, flags FROM locations WHERE folder_id=$f AND remote_id IS NOT NULL";
        cmd.Parameters.AddWithValue("$f", folderId);
        var map = new Dictionary<string, (long, MailFlags)>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) map[r.GetString(0)] = (r.GetInt64(1), (MailFlags)r.GetInt32(2));
        return map;
    }

    public void RemoveLocations(long folderId, IEnumerable<uint> uids)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM locations WHERE folder_id=$f AND uid=$u";
        var pf = cmd.Parameters.AddWithValue("$f", folderId);
        var pu = cmd.Parameters.Add("$u", SqliteType.Integer);
        foreach (var uid in uids) { pu.Value = (long)uid; cmd.ExecuteNonQuery(); }
        tx.Commit();
    }

    public void RemoveRemoteLocations(long folderId, IEnumerable<string> remoteIds)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM locations WHERE folder_id=$f AND remote_id=$r";
        cmd.Parameters.AddWithValue("$f", folderId);
        var pr = cmd.Parameters.Add("$r", SqliteType.Text);
        foreach (var id in remoteIds) { pr.Value = id; cmd.ExecuteNonQuery(); }
        tx.Commit();
    }

    /// <summary>Flags as the server has them, except where a change of yours is still on its way.</summary>
    public void SetFlags(long folderId, IEnumerable<(uint Uid, MailFlags Flags)> updates)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            UPDATE locations SET flags =
                ($fl & ~COALESCE((SELECT SUM(flag) FROM pending_flags p WHERE p.location_id = locations.id), 0))
                | COALESCE((SELECT SUM(flag) FROM pending_flags p WHERE p.location_id = locations.id AND p.is_on = 1), 0)
            WHERE folder_id=$f AND uid=$u
            """;
        cmd.Parameters.AddWithValue("$f", folderId);
        var pu = cmd.Parameters.Add("$u", SqliteType.Integer);
        var pfl = cmd.Parameters.Add("$fl", SqliteType.Integer);
        foreach (var (uid, flags) in updates) { pu.Value = (long)uid; pfl.Value = (int)flags; cmd.ExecuteNonQuery(); }
        tx.Commit();
    }

    public void SetLocationFlags(long locationId, MailFlags flags)
    {
        using var c = Open();
        Exec(c, "UPDATE locations SET flags=$fl WHERE id=$id", ("$fl", (int)flags), ("$id", locationId));
    }

    /// <summary>Sets flags on every copy of a message (Gmail labels, duplicates across folders).</summary>
    public void SetMessageFlags(long messageId, MailFlags add, MailFlags remove)
    {
        using var c = Open();
        Exec(c, "UPDATE locations SET flags=((flags | $add) & ~$rem) WHERE message_id=$m",
            ("$add", (int)add), ("$rem", (int)remove), ("$m", messageId));
    }

    public long AddLocation(long folderId, uint? uid, string? remoteId, long messageId, MailFlags flags)
    {
        using var c = Open();
        return AddLocation(c, folderId, uid, remoteId, messageId, flags);
    }

    private static long AddLocation(SqliteConnection c, long folderId, uint? uid, string? remoteId, long messageId, MailFlags flags)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO locations(folder_id, uid, remote_id, message_id, flags) VALUES($f, $u, $r, $m, $fl) RETURNING id";
        cmd.Parameters.AddWithValue("$f", folderId);
        cmd.Parameters.AddWithValue("$u", uid.HasValue ? (long)uid.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$r", (object?)remoteId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$m", messageId);
        cmd.Parameters.AddWithValue("$fl", (int)flags);
        var id = (long)cmd.ExecuteScalar()!;

        // Sent from here, the phone or anywhere else: whoever it went to is someone you know.
        using var sent = c.CreateCommand();
        sent.CommandText = "SELECT m.to_text, m.cc_text FROM folders f, messages m WHERE f.id = $f AND f.role = 'sent' AND m.id = $m";
        sent.Parameters.AddWithValue("$f", folderId);
        sent.Parameters.AddWithValue("$m", messageId);
        string[]? recipients = null;
        using (var r = sent.ExecuteReader())
            if (r.Read()) recipients = [r.GetString(0), r.GetString(1)];
        if (recipients is not null) AddWrittenTo(c, recipients);
        return id;
    }

    public void RemoveLocation(long locationId)
    {
        using var c = Open();
        Exec(c, "DELETE FROM locations WHERE id=$id", ("$id", locationId));
    }

    // --------------------------------------------------------------- messages

    public long? FindMessageByBlob(string blob) => ScalarLong("SELECT id FROM messages WHERE blob=$x", blob);

    public long? FindMessageByGmailId(ulong gmMsgId) => ScalarLong("SELECT id FROM messages WHERE gm_msgid=$x", (long)gmMsgId);

    /// <summary>
    /// Adds a downloaded message to the index (if its blob is new) and records where it lives.
    /// Returns the message id and the new location id.
    /// </summary>
    public (long MessageId, long LocationId) AddMessage(string blob, long size, ParsedMessage p, ulong? gmMsgId, ulong? gmThrId,
                           long folderId, uint? uid, string? remoteId, MailFlags flags)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();

        long id;
        using (var find = c.CreateCommand())
        {
            find.CommandText = "SELECT id FROM messages WHERE blob=$b";
            find.Parameters.AddWithValue("$b", blob);
            id = find.ExecuteScalar() is long existing ? existing : 0;
        }

        if (id == 0)
        {
            using var ins = c.CreateCommand();
            ins.CommandText = """
                INSERT INTO messages(blob, message_id, gm_msgid, gm_thrid, subject, from_name, from_addr, to_text, cc_text,
                                     date, size, has_attach, preview, in_reply_to, refs, thread_key)
                VALUES($b, $mid, $gm, $gt, $s, $fn, $fa, $to, $cc, $d, $sz, $at, $pv, $irt, $refs, $tk)
                RETURNING id;
                """;
            ins.Parameters.AddWithValue("$b", blob);
            ins.Parameters.AddWithValue("$mid", (object?)p.MessageId ?? DBNull.Value);
            ins.Parameters.AddWithValue("$gm", gmMsgId.HasValue ? (long)gmMsgId.Value : DBNull.Value);
            ins.Parameters.AddWithValue("$gt", gmThrId.HasValue ? (long)gmThrId.Value : DBNull.Value);
            ins.Parameters.AddWithValue("$s", p.Subject);
            ins.Parameters.AddWithValue("$fn", p.FromName);
            ins.Parameters.AddWithValue("$fa", p.FromAddress);
            ins.Parameters.AddWithValue("$to", p.ToText);
            ins.Parameters.AddWithValue("$cc", p.CcText);
            ins.Parameters.AddWithValue("$d", p.Date.ToUnixTimeMilliseconds());
            ins.Parameters.AddWithValue("$sz", size);
            ins.Parameters.AddWithValue("$at", p.HasAttachments ? 1 : 0);
            ins.Parameters.AddWithValue("$pv", p.Preview);
            ins.Parameters.AddWithValue("$irt", (object?)p.InReplyTo ?? DBNull.Value);
            ins.Parameters.AddWithValue("$refs", p.References);
            ins.Parameters.AddWithValue("$tk", gmThrId.HasValue ? "gm:" + gmThrId.Value : p.ThreadKey);
            id = (long)ins.ExecuteScalar()!;

            using var fts = c.CreateCommand();
            fts.CommandText = "INSERT INTO messages_fts(rowid, subject, sender, recipients, body) VALUES($id, $s, $f, $r, $b)";
            fts.Parameters.AddWithValue("$id", id);
            fts.Parameters.AddWithValue("$s", p.Subject);
            fts.Parameters.AddWithValue("$f", $"{p.FromName} {p.FromAddress}");
            fts.Parameters.AddWithValue("$r", $"{p.ToText} {p.CcText}");
            fts.Parameters.AddWithValue("$b", p.BodyText);
            fts.ExecuteNonQuery();

            if (p.Bounce is { } bounce) AddBounce(c, id, bounce);
        }

        var locationId = AddLocation(c, folderId, uid, remoteId, id, flags);
        tx.Commit();
        return (id, locationId);
    }

    private const string RowColumns = """
        m.id, l.id, l.folder_id, f.account_id, l.uid, l.remote_id, l.flags, m.subject, m.from_name, m.from_addr,
        m.to_text, m.cc_text, m.date, m.has_attach, m.preview, m.blob, m.thread_key, m.message_id, f.role, m.size, f.name,
        EXISTS(SELECT 1 FROM bounces b WHERE b.original = m.message_id)
        """;

    private static MessageRow ReadRow(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        LocationId = r.GetInt64(1),
        FolderId = r.GetInt64(2),
        AccountId = r.GetString(3),
        Uid = r.IsDBNull(4) ? 0 : (uint)r.GetInt64(4),
        RemoteId = r.IsDBNull(5) ? null : r.GetString(5),
        Flags = (MailFlags)r.GetInt32(6),
        Subject = r.GetString(7),
        FromName = r.GetString(8),
        FromAddress = r.GetString(9),
        ToText = r.GetString(10),
        CcText = r.GetString(11),
        Date = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(12)).ToLocalTime(),
        HasAttachments = r.GetInt64(13) != 0,
        Preview = r.GetString(14),
        Blob = r.GetString(15),
        ThreadKey = r.GetString(16),
        MessageId = r.IsDBNull(17) ? null : r.GetString(17),
        FolderRole = r.IsDBNull(18) ? null : r.GetString(18),
        Size = r.GetInt64(19),
        FolderName = r.GetString(20),
        Bounced = r.GetInt64(21) != 0,
    };

    public List<MessageRow> ListFolder(long folderId, int limit = 100_000)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"""
            SELECT {RowColumns} FROM locations l
            JOIN messages m ON m.id = l.message_id
            JOIN folders f ON f.id = l.folder_id
            WHERE l.folder_id = $f AND (l.flags & 8) = 0
            ORDER BY m.date DESC LIMIT $n
            """;
        cmd.Parameters.AddWithValue("$f", folderId);
        cmd.Parameters.AddWithValue("$n", limit);
        return ReadRows(cmd);
    }

    /// <summary>All folders with a role (e.g. every account's inbox), one row per message.</summary>
    public List<MessageRow> ListByRole(string role, int limit = 100_000)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"""
            SELECT {RowColumns} FROM locations l
            JOIN messages m ON m.id = l.message_id
            JOIN folders f ON f.id = l.folder_id
            WHERE f.role = $r AND (l.flags & 8) = 0
            GROUP BY m.id
            ORDER BY m.date DESC LIMIT $n
            """;
        cmd.Parameters.AddWithValue("$r", role);
        cmd.Parameters.AddWithValue("$n", limit);
        return ReadRows(cmd);
    }

    public List<MessageRow> ListThread(string threadKey)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"""
            SELECT {RowColumns} FROM locations l
            JOIN messages m ON m.id = l.message_id
            JOIN folders f ON f.id = l.folder_id
            WHERE m.thread_key = $t AND (l.flags & 8) = 0
            GROUP BY m.id ORDER BY m.date
            """;
        cmd.Parameters.AddWithValue("$t", threadKey);
        return ReadRows(cmd);
    }

    /// <summary>
    /// Search across every account (or one folder): words, phrases and filters, see <see cref="MailQuery"/>.
    /// Junk, Trash and Snoozed are left out unless the query names them.
    /// </summary>
    public List<MessageRow> Search(string text, long? folderId = null, int limit = 2000)
    {
        var q = MailQuery.Parse(text);
        if (q.IsEmpty) return new();

        using var c = Open();
        using var cmd = c.CreateCommand();
        var where = new List<string> { "(l.flags & 8) = 0" };
        if (q.Fts.Length > 0) { where.Add("messages_fts MATCH $q"); cmd.Parameters.AddWithValue("$q", q.Fts); }
        if (q.Unread is bool unread) where.Add(unread ? "(l.flags & 1) = 0" : "(l.flags & 1) <> 0");
        if (q.Flagged is bool flagged) where.Add(flagged ? "(l.flags & 4) <> 0" : "(l.flags & 4) = 0");
        if (q.Answered) where.Add("(l.flags & 2) <> 0");
        if (q.HasAttachment) where.Add("m.has_attach = 1");
        // Mail from people you know (not your own Sent and Drafts).
        if (q.FromContacts) where.Add(KnownSender(cmd, "m.from_addr") + " AND (f.role IS NULL OR f.role NOT IN ('drafts', 'sent'))");
        if (q.After is { } after) { where.Add("m.date >= $after"); cmd.Parameters.AddWithValue("$after", after.ToUnixTimeMilliseconds()); }
        if (q.Before is { } before) { where.Add("m.date < $before"); cmd.Parameters.AddWithValue("$before", before.ToUnixTimeMilliseconds()); }

        if (folderId.HasValue) { where.Add("l.folder_id = $f"); cmd.Parameters.AddWithValue("$f", folderId.Value); }
        else if (q.Roles.Count > 0 || q.FolderNames.Count > 0)
        {
            var any = new List<string>();
            for (var i = 0; i < q.Roles.Count; i++) { any.Add($"f.role = $role{i}"); cmd.Parameters.AddWithValue($"$role{i}", q.Roles[i]); }
            for (var i = 0; i < q.FolderNames.Count; i++)
            {
                any.Add($"(f.name = $fname{i} COLLATE NOCASE OR f.path = $fname{i} COLLATE NOCASE)");
                cmd.Parameters.AddWithValue($"$fname{i}", q.FolderNames[i]);
            }
            where.Add("(" + string.Join(" OR ", any) + ")");
        }
        else
        {
            // Gmail's All Mail / Important hold copies of everything; the rest is the usual places unless asked.
            where.Add("(f.role IS NULL OR f.role NOT IN ('all', 'important'))");
            if (!q.Anywhere)
            {
                where.Add("(f.role IS NULL OR f.role NOT IN ('junk', 'trash'))");
                where.Add("f.name <> 'Snoozed' COLLATE NOCASE");
            }
        }

        cmd.CommandText = $"""
            SELECT {RowColumns} FROM locations l
            JOIN messages m ON m.id = l.message_id
            JOIN folders f ON f.id = l.folder_id
            {(q.Fts.Length > 0 ? "JOIN messages_fts s ON s.rowid = m.id" : "")}
            WHERE {string.Join(" AND ", where)}
            GROUP BY m.id
            ORDER BY m.date DESC LIMIT $n
            """;
        cmd.Parameters.AddWithValue("$n", limit);
        return ReadRows(cmd);
    }

    public MessageRow? GetRowByLocation(long locationId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"""
            SELECT {RowColumns} FROM locations l
            JOIN messages m ON m.id = l.message_id
            JOIN folders f ON f.id = l.folder_id
            WHERE l.id = $id
            """;
        cmd.Parameters.AddWithValue("$id", locationId);
        return ReadRows(cmd).FirstOrDefault();
    }

    /// <summary>Every server copy of one message.</summary>
    public List<MessageRow> GetLocations(long messageId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"""
            SELECT {RowColumns} FROM locations l
            JOIN messages m ON m.id = l.message_id
            JOIN folders f ON f.id = l.folder_id
            WHERE m.id = $id
            """;
        cmd.Parameters.AddWithValue("$id", messageId);
        return ReadRows(cmd);
    }

    private static List<MessageRow> ReadRows(SqliteCommand cmd)
    {
        var list = new List<MessageRow>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(ReadRow(r));
        return list;
    }

    public Dictionary<long, int> UnreadCounts()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT folder_id, COUNT(*) FROM locations WHERE (flags & 1) = 0 AND (flags & 8) = 0 GROUP BY folder_id";
        var map = new Dictionary<long, int>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) map[r.GetInt64(0)] = r.GetInt32(1);
        return map;
    }

    /// <summary>
    /// Domains you have an established relationship with: senders with at least <paramref name="minMessages"/>
    /// messages, plus every domain in your contacts. Used to spot look-alike domains.
    /// </summary>
    public HashSet<string> KnownSenderDomains(int minMessages = 3)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var c = Open();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """
                SELECT lower(substr(from_addr, instr(from_addr, '@') + 1)) AS d FROM messages
                WHERE instr(from_addr, '@') > 0 GROUP BY d HAVING COUNT(*) >= $n
                """;
            cmd.Parameters.AddWithValue("$n", minMessages);
            using var r = cmd.ExecuteReader();
            while (r.Read()) set.Add(r.GetString(0));
        }
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT lower(substr(email, instr(email, '@') + 1)) FROM contact_emails WHERE instr(email, '@') > 0";
            using var r = cmd.ExecuteReader();
            while (r.Read()) set.Add(r.GetString(0));
        }
        return set;
    }

    public int UnreadCountByRole(string role)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(DISTINCT l.message_id) FROM locations l JOIN folders f ON f.id = l.folder_id
            WHERE f.role = $r AND (l.flags & 1) = 0 AND (l.flags & 8) = 0
            """;
        cmd.Parameters.AddWithValue("$r", role);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    /// <summary>Removes messages no folder refers to any more, and their .eml files.</summary>
    public int CollectGarbage(BlobStore blobs)
    {
        using var c = Open();
        var orphans = new List<(long Id, string Blob)>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT id, blob FROM messages WHERE NOT EXISTS (SELECT 1 FROM locations l WHERE l.message_id = messages.id)";
            using var r = cmd.ExecuteReader();
            while (r.Read()) orphans.Add((r.GetInt64(0), r.GetString(1)));
        }
        using (var tx = c.BeginTransaction())
        {
            foreach (var (id, _) in orphans)
            {
                Exec(c, "DELETE FROM messages_fts WHERE rowid=$id", ("$id", id));
                Exec(c, "DELETE FROM messages WHERE id=$id", ("$id", id));
            }
            tx.Commit();
        }
        foreach (var (_, blob) in orphans) blobs.Delete(blob);
        return orphans.Count;
    }

    public (long Messages, long Locations) Stats()
    {
        using var c = Open();
        return (ScalarLong(c, "SELECT COUNT(*) FROM messages") ?? 0, ScalarLong(c, "SELECT COUNT(*) FROM locations") ?? 0);
    }

    // ---------------------------------------------------------------- helpers

    private long? ScalarLong(string sql, object arg)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$x", arg);
        return cmd.ExecuteScalar() is long v ? v : null;
    }

    private static long? ScalarLong(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar() is long v ? v : null;
    }

    internal static void Exec(SqliteConnection c, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    internal static string ToJson<T>(T value) => JsonSerializer.Serialize(value);
    internal static T FromJson<T>(string json) where T : new() =>
        string.IsNullOrWhiteSpace(json) ? new T() : JsonSerializer.Deserialize<T>(json) ?? new T();
}
