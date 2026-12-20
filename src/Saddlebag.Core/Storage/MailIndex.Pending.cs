namespace Saddlebag.Core.Storage;

/// <summary>A read/flag change made here that the server hasn't confirmed yet.</summary>
public sealed record PendingFlag(long LocationId, long MessageId, long FolderId, uint Uid, MailFlags Flag, bool On, long Stamp, int Attempts);

public sealed partial class MailIndex
{
    /// <summary>Your own addresses (set by the app): never "someone you know", or your server's own notifications would count.</summary>
    public Func<IEnumerable<string>>? OwnAddresses { get; set; }

    private void CreatePendingSchema(Microsoft.Data.Sqlite.SqliteConnection c)
    {
        Exec(c, """
            -- Flag changes still to be sent to the server. Gone with the copy they belong to.
            CREATE TABLE IF NOT EXISTS pending_flags(
              location_id INTEGER NOT NULL REFERENCES locations(id) ON DELETE CASCADE,
              flag INTEGER NOT NULL,
              is_on INTEGER NOT NULL,
              stamp INTEGER NOT NULL,
              attempts INTEGER NOT NULL DEFAULT 0,
              PRIMARY KEY(location_id, flag));

            -- Everyone your sent mail went to. ("collected" won't do: imports put every sender in it, newsletters too.)
            CREATE TABLE IF NOT EXISTS written_to(email TEXT PRIMARY KEY COLLATE NOCASE) WITHOUT ROWID;
            """);

        // Once: before this queue existed a change could be lost while the server was away, and the
        // "only what changed" sync never noticed. Forgetting the marks makes the next sync read every flag again.
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT OR IGNORE INTO meta(key, value) VALUES('flags_reread', '1')";
        if (cmd.ExecuteNonQuery() > 0) Exec(c, "UPDATE folders SET highest_modseq = 0");

        // Once: fill the list from the sent mail that's already here; AddMessage keeps it up after that.
        cmd.CommandText = "INSERT OR IGNORE INTO meta(key, value) VALUES('written_to_filled', '1')";
        if (cmd.ExecuteNonQuery() > 0)
        {
            var recipients = new List<string>();
            cmd.CommandText = """
                SELECT m.to_text, m.cc_text FROM messages m JOIN locations l ON l.message_id = m.id JOIN folders f ON f.id = l.folder_id
                WHERE f.role = 'sent'
                """;
            using (var r = cmd.ExecuteReader())
                while (r.Read()) { recipients.Add(r.GetString(0)); recipients.Add(r.GetString(1)); }
            AddWrittenTo(c, recipients);
        }
        tx.Commit();
    }

    /// <summary>Remembers people you've written to; takes addresses or whole To/Cc lines.</summary>
    public void AddWrittenTo(IEnumerable<string> recipients)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        AddWrittenTo(c, recipients);
        tx.Commit();
    }

    private static void AddWrittenTo(Microsoft.Data.Sqlite.SqliteConnection c, IEnumerable<string> recipients)
    {
        foreach (var address in recipients.SelectMany(t => AddressInText().Matches(t)).Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase))
            Exec(c, "INSERT OR IGNORE INTO written_to(email) VALUES($e)", ("$e", address));
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"[^\s<>,;""()]+@[^\s<>,;""()]+")]
    private static partial System.Text.RegularExpressions.Regex AddressInText();

    /// <summary>Notes a flag change for every server copy of these messages. Returns the accounts involved.</summary>
    public List<string> QueueFlags(IEnumerable<long> messageIds, MailFlags flag, bool on)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var accounts = new HashSet<string>();
        var stamp = DateTime.UtcNow.Ticks;
        foreach (var id in messageIds.Distinct())
        {
            Exec(c, """
                INSERT INTO pending_flags(location_id, flag, is_on, stamp)
                SELECT id, $fl, $on, $s FROM locations WHERE message_id = $m AND uid IS NOT NULL AND remote_id IS NULL
                ON CONFLICT(location_id, flag) DO UPDATE SET is_on = $on, stamp = $s, attempts = 0
                """, ("$fl", (int)flag), ("$on", on ? 1 : 0), ("$s", stamp), ("$m", id));
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                SELECT DISTINCT f.account_id FROM locations l JOIN folders f ON f.id = l.folder_id
                WHERE l.message_id = $m AND l.uid IS NOT NULL AND l.remote_id IS NULL
                """;
            cmd.Parameters.AddWithValue("$m", id);
            using var r = cmd.ExecuteReader();
            while (r.Read()) accounts.Add(r.GetString(0));
        }
        tx.Commit();
        return accounts.ToList();
    }

    public List<PendingFlag> PendingFlags(string accountId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT p.location_id, l.message_id, l.folder_id, l.uid, p.flag, p.is_on, p.stamp, p.attempts
            FROM pending_flags p JOIN locations l ON l.id = p.location_id JOIN folders f ON f.id = l.folder_id
            WHERE f.account_id = $a ORDER BY p.stamp
            """;
        cmd.Parameters.AddWithValue("$a", accountId);
        var list = new List<PendingFlag>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new PendingFlag(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), (uint)r.GetInt64(3), (MailFlags)r.GetInt32(4), r.GetInt64(5) != 0, r.GetInt64(6), r.GetInt32(7)));
        return list;
    }

    /// <summary>The server has these now. One changed again meanwhile (newer stamp) stays queued.</summary>
    public void ClearPending(IEnumerable<PendingFlag> done)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var p in done)
            Exec(c, "DELETE FROM pending_flags WHERE location_id = $l AND flag = $f AND stamp = $s",
                ("$l", p.LocationId), ("$f", (int)p.Flag), ("$s", p.Stamp));
        tx.Commit();
    }

    /// <summary>The server refused these: try a few more times, then give up and let the server's version stand.</summary>
    public void FailPending(IEnumerable<PendingFlag> refused, int maxAttempts = 5)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var p in refused)
        {
            if (p.Attempts + 1 >= maxAttempts)
            {
                Exec(c, "DELETE FROM pending_flags WHERE location_id = $l AND flag = $f AND stamp = $s",
                    ("$l", p.LocationId), ("$f", (int)p.Flag), ("$s", p.Stamp));
                Exec(c, "UPDATE folders SET highest_modseq = 0 WHERE id = $f", ("$f", p.FolderId)); // read the server's flags again
            }
            else Exec(c, "UPDATE pending_flags SET attempts = attempts + 1 WHERE location_id = $l AND flag = $f", ("$l", p.LocationId), ("$f", (int)p.Flag));
        }
        tx.Commit();
    }

    /// <summary>When the newest mail of an import account (kept on this PC only) was brought in.</summary>
    public DateTimeOffset? LastImport(string accountId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT MAX(imported) FROM import_log WHERE account_id = $a";
        cmd.Parameters.AddWithValue("$a", accountId);
        return cmd.ExecuteScalar() is string s && DateTimeOffset.TryParse(s, out var d) ? d.ToLocalTime() : null;
    }

    /// <summary>SQL for "this sender is someone you know": address book or someone you've written to, but not yourself.</summary>
    private string KnownSender(Microsoft.Data.Sqlite.SqliteCommand cmd, string column)
    {
        var sql = $"{column} COLLATE NOCASE IN (SELECT email FROM contact_emails UNION SELECT email FROM written_to)";
        var own = OwnAddresses?.Invoke().ToList() ?? [];
        if (own.Count == 0) return sql;
        for (var i = 0; i < own.Count; i++) cmd.Parameters.AddWithValue($"$own{i}", own[i]);
        return $"({sql} AND {column} COLLATE NOCASE NOT IN ({string.Join(", ", own.Select((_, i) => $"$own{i}"))}))";
    }
}
