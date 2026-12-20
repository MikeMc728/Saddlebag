using Microsoft.Data.Sqlite;
using MimeKit;

namespace Saddlebag.Core.Storage;

public sealed partial class MailIndex
{
    public List<string> ContactBooks()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT book FROM contacts ORDER BY book";
        var list = new List<string>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        if (!list.Contains("Personal")) list.Insert(0, "Personal");
        return list;
    }

    public List<Contact> ListContacts(string? book = null)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, book, display_name, first_name, last_name, nickname, emails, phones, organization, notes, source_uid FROM contacts"
                          + (book is null ? "" : " WHERE book=$b")
                          + " ORDER BY COALESCE(NULLIF(display_name,''), first_name || ' ' || last_name) COLLATE NOCASE";
        if (book is not null) cmd.Parameters.AddWithValue("$b", book);
        var list = new List<Contact>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new Contact
            {
                Id = r.GetInt64(0),
                Book = r.GetString(1),
                DisplayName = r.GetString(2),
                FirstName = r.GetString(3),
                LastName = r.GetString(4),
                Nickname = r.GetString(5),
                Emails = FromJson<List<string>>(r.GetString(6)),
                Phones = FromJson<List<string>>(r.GetString(7)),
                Organization = r.GetString(8),
                Notes = r.GetString(9),
                SourceUid = r.IsDBNull(10) ? null : r.GetString(10),
            });
        }
        return list;
    }

    /// <summary>Insert or update. Contacts with a SourceUid (imported) are matched on book + uid.</summary>
    public long SaveContact(Contact ct)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();

        if (ct.Id == 0 && ct.SourceUid is not null)
        {
            using var find = c.CreateCommand();
            find.CommandText = "SELECT id FROM contacts WHERE book=$b AND source_uid=$u";
            find.Parameters.AddWithValue("$b", ct.Book);
            find.Parameters.AddWithValue("$u", ct.SourceUid);
            if (find.ExecuteScalar() is long existing) ct.Id = existing;
        }

        using var cmd = c.CreateCommand();
        cmd.CommandText = ct.Id == 0
            ? """
              INSERT INTO contacts(book, display_name, first_name, last_name, nickname, emails, phones, organization, notes, source_uid, updated)
              VALUES($b, $dn, $fn, $ln, $nn, $em, $ph, $org, $no, $src, $t) RETURNING id;
              """
            : """
              UPDATE contacts SET book=$b, display_name=$dn, first_name=$fn, last_name=$ln, nickname=$nn, emails=$em, phones=$ph,
                     organization=$org, notes=$no, source_uid=$src, updated=$t WHERE id=$id RETURNING id;
              """;
        cmd.Parameters.AddWithValue("$id", ct.Id);
        cmd.Parameters.AddWithValue("$b", ct.Book);
        cmd.Parameters.AddWithValue("$dn", ct.DisplayName);
        cmd.Parameters.AddWithValue("$fn", ct.FirstName);
        cmd.Parameters.AddWithValue("$ln", ct.LastName);
        cmd.Parameters.AddWithValue("$nn", ct.Nickname);
        cmd.Parameters.AddWithValue("$em", ToJson(ct.Emails));
        cmd.Parameters.AddWithValue("$ph", ToJson(ct.Phones));
        cmd.Parameters.AddWithValue("$org", ct.Organization);
        cmd.Parameters.AddWithValue("$no", ct.Notes);
        cmd.Parameters.AddWithValue("$src", (object?)ct.SourceUid ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", DateTimeOffset.Now.ToString("O"));
        ct.Id = (long)cmd.ExecuteScalar()!;

        Exec(c, "DELETE FROM contact_emails WHERE contact_id=$id", ("$id", ct.Id));
        foreach (var e in ct.Emails.Where(e => !string.IsNullOrWhiteSpace(e)))
            Exec(c, "INSERT INTO contact_emails(contact_id, email) VALUES($id, $e)", ("$id", ct.Id), ("$e", e.Trim()));

        tx.Commit();
        return ct.Id;
    }

    public void DeleteContact(long id)
    {
        using var c = Open();
        Exec(c, "DELETE FROM contacts WHERE id=$id", ("$id", id));
    }

    /// <summary>Remembers an address you've written to or received from (Thunderbird's "Collected Addresses").</summary>
    public void CollectAddress(string email, string? name, int uses = 1)
    {
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@')) return;
        using var c = Open();
        Exec(c, """
            INSERT INTO collected(email, name, uses, last_used) VALUES($e, $n, $u, $t)
            ON CONFLICT(email) DO UPDATE SET uses = uses + $u, last_used = $t,
              name = CASE WHEN $n <> '' THEN $n ELSE name END
            """, ("$e", email.Trim()), ("$n", name?.Trim() ?? ""), ("$u", uses), ("$t", DateTimeOffset.Now.ToString("O")));
    }

    public void CollectAddresses(IEnumerable<MailboxAddress> addresses)
    {
        foreach (var a in addresses) CollectAddress(a.Address, a.Name);
    }

    /// <summary>
    /// Autocomplete for To/Cc. Typed: contacts first, then people you've written to or collected (most used and most recent
    /// first), then people who've written to you, leaving out automated senders. Empty: the people you deal with most.
    /// Never your own addresses.
    /// </summary>
    public List<AddressSuggestion> SuggestAddresses(string prefix, int limit = 12)
    {
        prefix = prefix.Trim();
        var own = (OwnAddresses?.Invoke() ?? []).Select(a => a.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var people = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);
        Candidate Get(string email) => people.TryGetValue(email, out var x) ? x : people[email] = new Candidate(email);

        using var c = Open();
        void Read(string sql, Action<SqliteDataReader> row)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            using var r = cmd.ExecuteReader();
            while (r.Read()) if (!r.IsDBNull(0) && r.GetString(0).Trim().Length > 0) row(r);
        }

        Read("""
            SELECT ce.email, COALESCE(NULLIF(ct.display_name,''), TRIM(ct.first_name || ' ' || ct.last_name)), ct.nickname
            FROM contact_emails ce JOIN contacts ct ON ct.id = ce.contact_id
            """, r => { var x = Get(r.GetString(0).Trim()); x.Contact = true; x.Name = r.GetString(1); x.Nickname = r.GetString(2); });
        Read("SELECT email, name, uses FROM collected", r =>
        {
            var x = Get(r.GetString(0).Trim()); x.Uses += r.GetInt32(2); x.Known = true;
            if (x.Name.Length == 0) x.Name = r.GetString(1);
        });
        Read("SELECT email FROM written_to", r => { var x = Get(r.GetString(0).Trim()); x.Known = true; x.Uses += 1; });
        // Senders: their latest name, when they last wrote and how often.
        Read("SELECT from_addr, from_name, MAX(date), COUNT(*) FROM messages WHERE from_addr <> '' GROUP BY from_addr COLLATE NOCASE", r =>
        {
            var email = r.GetString(0).Trim();
            if (!people.TryGetValue(email, out var x))
            {
                if (LooksAutomated(email)) return;
                x = Get(email);
            }
            if (x.Name.Length == 0) x.Name = r.GetString(1);
            x.Last = Math.Max(x.Last, r.GetInt64(2));
            x.Received += r.GetInt32(3);
        });

        var list = people.Values.Where(x => !own.Contains(x.Email));
        list = prefix.Length == 0
            ? list.Where(x => x.Contact || x.Known)
            : list.Where(x => x.Matches(prefix));
        return list
            .OrderByDescending(x => x.Contact)
            .ThenByDescending(x => x.Known)
            .ThenByDescending(x => x.Known ? x.Uses * 10 + x.Received : x.Received)
            .ThenByDescending(x => x.Last)
            .Take(limit)
            .Select(x => new AddressSuggestion(x.Name.Trim().Trim('"', '\'').Trim(), x.Email, x.Contact))
            .ToList();
    }

    /// <summary>Addresses no one reads replies to: no-reply, notifications, bounces and the like.</summary>
    public static bool LooksAutomated(string email)
    {
        var local = email.Split('@')[0].ToLowerInvariant();
        string[] words = ["noreply", "no-reply", "no_reply", "donotreply", "do-not-reply", "do_not_reply", "mailer-daemon", "postmaster",
            "bounce", "notification", "notify", "alert", "newsletter", "news", "marketing", "mailer", "automated", "auto-confirm", "updates"];
        return words.Any(local.Contains);
    }

    private sealed class Candidate(string email)
    {
        public string Email { get; } = email;
        public string Name { get; set; } = "";
        public string Nickname { get; set; } = "";
        public bool Contact { get; set; }
        public bool Known { get; set; }
        public int Uses { get; set; }
        public int Received { get; set; }
        public long Last { get; set; }

        /// <summary>The address starts with it, or a word of the name or nickname does ("mc" finds "Michael McCarthy").</summary>
        public bool Matches(string prefix) =>
            Email.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            Nickname.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            Name.Split([' ', '.', '-', '"', '\'', '(', ','], StringSplitOptions.RemoveEmptyEntries).Any(w => w.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    public Contact? FindContactByEmail(string email)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT contact_id FROM contact_emails WHERE email=$e LIMIT 1";
        cmd.Parameters.AddWithValue("$e", email);
        if (cmd.ExecuteScalar() is not long id) return null;
        return ListContacts().FirstOrDefault(x => x.Id == id);
    }
}
