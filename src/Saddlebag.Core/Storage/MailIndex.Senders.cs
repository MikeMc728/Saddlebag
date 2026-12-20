namespace Saddlebag.Core.Storage;

/// <summary>One sender address: how much they send and what came last.</summary>
public sealed record SenderStat(string Address, string Name, int Total, int Unread, DateTimeOffset Last, string LastSubject, string LastBlob);

public sealed partial class MailIndex
{
    /// <summary>
    /// Who sends you mail, per sender address: received mail only (not Sent, Drafts, Junk or Trash), each message once.
    /// With <paramref name="toAddress"/>: only mail sent to that address (To or Cc).
    /// </summary>
    public List<SenderStat> SenderStats(string? toAddress = null)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        // MAX(m.date) makes SQLite take the other bare columns (name, subject, blob) from the newest message.
        cmd.CommandText = $"""
            SELECT lower(m.from_addr), MAX(m.date), m.from_name, m.subject, m.blob,
                   COUNT(DISTINCT m.id), COUNT(DISTINCT CASE WHEN (l.flags & 1) = 0 THEN m.id END)
            FROM locations l
            JOIN messages m ON m.id = l.message_id
            JOIN folders f ON f.id = l.folder_id
            WHERE (l.flags & 8) = 0 AND m.from_addr <> ''
              AND (f.role IS NULL OR f.role NOT IN ('sent', 'drafts', 'junk', 'trash'))
              {(toAddress is null ? "" : "AND (m.to_text LIKE $like OR m.cc_text LIKE $like)")}
            GROUP BY lower(m.from_addr)
            """;
        if (toAddress is not null) cmd.Parameters.AddWithValue("$like", "%" + toAddress + "%");
        var list = new List<SenderStat>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new SenderStat(r.GetString(0), r.GetString(2), r.GetInt32(5), r.GetInt32(6),
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)).ToLocalTime(), r.GetString(3), r.GetString(4)));
        return list;
    }

    /// <summary>Every copy of mail from one address in your received folders (for "mark all read" / "delete all").</summary>
    public List<MessageRow> ListFromSender(string address)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"""
            SELECT {RowColumns} FROM locations l
            JOIN messages m ON m.id = l.message_id
            JOIN folders f ON f.id = l.folder_id
            WHERE m.from_addr = $a COLLATE NOCASE AND (l.flags & 8) = 0
              AND (f.role IS NULL OR f.role NOT IN ('sent', 'drafts', 'junk', 'trash', 'all', 'important'))
            ORDER BY m.date DESC
            """;
        cmd.Parameters.AddWithValue("$a", address);
        return ReadRows(cmd);
    }

    /// <summary>Everyone IsContact says yes to, in one go (for sorting a whole list): contacts and people you've written to, not yourself.</summary>
    public HashSet<string> KnownAddresses()
    {
        var own = (OwnAddresses?.Invoke() ?? []).Select(a => a.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT email FROM contact_emails UNION SELECT email FROM written_to";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            if (!r.IsDBNull(0) && r.GetString(0).Trim() is { Length: > 0 } e && !own.Contains(e)) set.Add(e);
        return set;
    }

    /// <summary>Someone you know: in your address book, or an address you've written to. Never yourself.</summary>
    public bool IsContact(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return false;
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT 1 WHERE {KnownSender(cmd, "$e")}";
        cmd.Parameters.AddWithValue("$e", address.Trim());
        return cmd.ExecuteScalar() is not null;
    }
}
