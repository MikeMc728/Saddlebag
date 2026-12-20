namespace Saddlebag.Core.Storage;

/// <summary>
/// What a contact looked like on both sides at the last sync with a contacts server (CardDAV):
/// the card's address and version on the server, a fingerprint of the contact here, and the
/// server's card text (so fields Saddlebag doesn't show, such as photos and addresses, survive an edit here).
/// </summary>
public sealed record ContactLink(string AccountId, long ContactId, string Href, string ETag, string Hash, string Card);

public sealed partial class MailIndex
{
    private static void CreateContactSyncSchema(Microsoft.Data.Sqlite.SqliteConnection c)
    {
        // No foreign key to contacts on purpose: a link whose contact is gone means "deleted here, delete it there too".
        Exec(c, """
            CREATE TABLE IF NOT EXISTS contact_links(
              account_id TEXT NOT NULL,
              href TEXT NOT NULL,
              contact_id INTEGER NOT NULL,
              etag TEXT NOT NULL DEFAULT '',
              hash TEXT NOT NULL DEFAULT '',
              card TEXT NOT NULL DEFAULT '',
              PRIMARY KEY(account_id, href));
            CREATE INDEX IF NOT EXISTS ix_contact_links_contact ON contact_links(contact_id);
            """);
    }

    public List<ContactLink> ContactLinks(string accountId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT account_id, contact_id, href, etag, hash, card FROM contact_links WHERE account_id = $a";
        cmd.Parameters.AddWithValue("$a", accountId);
        var list = new List<ContactLink>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new ContactLink(r.GetString(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)));
        return list;
    }

    public void SaveContactLink(ContactLink link)
    {
        using var c = Open();
        Exec(c, """
            INSERT INTO contact_links(account_id, href, contact_id, etag, hash, card) VALUES($a, $h, $c, $e, $x, $card)
            ON CONFLICT(account_id, href) DO UPDATE SET contact_id = $c, etag = $e, hash = $x, card = $card
            """,
            ("$a", link.AccountId), ("$h", link.Href), ("$c", link.ContactId), ("$e", link.ETag), ("$x", link.Hash), ("$card", link.Card));
    }

    public void DeleteContactLink(string accountId, string href)
    {
        using var c = Open();
        Exec(c, "DELETE FROM contact_links WHERE account_id = $a AND href = $h", ("$a", accountId), ("$h", href));
    }

    public Contact? GetContact(long id) => ListContacts().FirstOrDefault(x => x.Id == id);

    public string? GetMeta(string key)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE key = $k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    public void SetMeta(string key, string value)
    {
        using var c = Open();
        Exec(c, "INSERT INTO meta(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value = $v", ("$k", key), ("$v", value));
    }
}
