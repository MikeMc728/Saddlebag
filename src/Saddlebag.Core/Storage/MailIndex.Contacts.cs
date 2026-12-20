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

    /// <summary>Autocomplete for To/Cc: contacts first, then collected addresses, by how often used.</summary>
    public List<AddressSuggestion> SuggestAddresses(string prefix, int limit = 12)
    {
        prefix = prefix.Trim();
        if (prefix.Length == 0) return new();
        var like = prefix.Replace("%", "").Replace("_", "") + "%";
        var anywhere = "%" + like;

        using var c = Open();
        var results = new List<AddressSuggestion>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """
                SELECT COALESCE(NULLIF(ct.display_name,''), TRIM(ct.first_name || ' ' || ct.last_name)), ce.email
                FROM contact_emails ce JOIN contacts ct ON ct.id = ce.contact_id
                WHERE ce.email LIKE $like OR ct.display_name LIKE $any OR ct.first_name LIKE $like
                   OR ct.last_name LIKE $like OR ct.nickname LIKE $like
                LIMIT $n
                """;
            cmd.Parameters.AddWithValue("$like", like);
            cmd.Parameters.AddWithValue("$any", anywhere);
            cmd.Parameters.AddWithValue("$n", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                if (seen.Add(r.GetString(1))) results.Add(new(r.GetString(0), r.GetString(1), true));
        }

        if (results.Count < limit)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT name, email FROM collected WHERE email LIKE $like OR name LIKE $any ORDER BY uses DESC, last_used DESC LIMIT $n";
            cmd.Parameters.AddWithValue("$like", like);
            cmd.Parameters.AddWithValue("$any", anywhere);
            cmd.Parameters.AddWithValue("$n", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read() && results.Count < limit)
                if (seen.Add(r.GetString(1))) results.Add(new(r.GetString(0), r.GetString(1), false));
        }
        return results;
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
