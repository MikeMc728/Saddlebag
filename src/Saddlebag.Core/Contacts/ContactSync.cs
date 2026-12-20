using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Import;
using Saddlebag.Core.Security;
using Saddlebag.Core.Storage;

namespace Saddlebag.Core.Contacts;

public sealed class ContactSyncResult
{
    public bool DryRun { get; init; }
    public bool Stopped { get; set; }
    public string Book { get; set; } = "";
    public int OnServer { get; set; }
    public int Here { get; set; }
    public int Uploaded { get; set; }
    public int UpdatedThere { get; set; }
    public int DeletedThere { get; set; }
    public int Downloaded { get; set; }
    public int UpdatedHere { get; set; }
    public int DeletedHere { get; set; }
    public int Matched { get; set; }
    public List<string> Notes { get; } = new();

    public int Changes => Uploaded + UpdatedThere + DeletedThere + Downloaded + UpdatedHere + DeletedHere + Matched;

    public override string ToString()
    {
        if (Stopped) return "Stopped, nothing changed: " + string.Join(" ", Notes);
        var parts = new List<string>();
        void Add(int n, string what) { if (n > 0) parts.Add($"{n} {what}"); }
        Add(Uploaded, "sent to the server");
        Add(UpdatedThere, "updated on the server");
        Add(DeletedThere, "deleted on the server");
        Add(Downloaded, "new from the server");
        Add(UpdatedHere, "updated here");
        Add(DeletedHere, "deleted here");
        Add(Matched, "matched up");
        var what = parts.Count == 0 ? "already in step" : string.Join(", ", parts);
        // The totals as they stand (or would stand) after the sync, not before it.
        var here = Here + Downloaded - DeletedHere;
        var there = OnServer + Uploaded - DeletedThere;
        return (DryRun ? "Would do: " : "") + what + $" ({here} here, {there} on the server{(DryRun ? " afterwards" : "")})";
    }
}

/// <summary>
/// Two-way sync between Saddlebag's contacts and one address book on a CardDAV server
/// (mailcow/SOGo, Nextcloud, ...), so a phone that syncs with the server sees the same people.
///
/// Changes are found by comparing with the last sync: the server's version tag (ETag) for the
/// server side, a fingerprint of the fields for this side. Changed on both sides: the server's copy
/// wins (it's usually the phone, edited later). Deleted on one side and unchanged on the other: deleted
/// on both. A sync that would delete a lot at once stops without changing anything.
/// The first sync matches people that are on both sides already, so nobody is doubled.
/// </summary>
public sealed class ContactSync(AccountStore accounts, CredentialStore creds, MailIndex index)
{
    /// <summary>More deletions than this in one go (and more than a fifth of the book) stops the sync.</summary>
    public const int SafeDeletes = 5;

    public Action<string>? Log { get; set; }

    public static string MetaKey(string accountId) => "contacts_sync:" + accountId;

    public async Task<ContactSyncResult> SyncAsync(AccountConfig a, bool dryRun, CancellationToken ct, bool allowManyDeletes = false)
    {
        var result = new ContactSyncResult { DryRun = dryRun };
        if (string.IsNullOrWhiteSpace(a.ContactsServer)) throw new CardDavException("No contacts server is set for " + a);
        var user = a.Imap?.UserName is { Length: > 0 } u ? u : a.Email;
        var password = creds.Get(CredentialStore.ImapKey(a.Id)) ?? throw new CardDavException("No password saved for " + a);
        var server = new Uri(a.ContactsServer);
        using var dav = new CardDavClient(server, user, password, a.ContactsConnectTo);

        // ---- which address book
        var bookHref = a.ContactsBook;
        if (bookHref is null)
        {
            var books = await dav.FindAddressBooksAsync(ct);
            var book = books.FirstOrDefault(b => b.Href.TrimEnd('/').EndsWith("/personal", StringComparison.OrdinalIgnoreCase)) ?? books.FirstOrDefault()
                       ?? throw new CardDavException("There's no address book on the server.");
            bookHref = book.Href;
            result.Notes.Add($"Using the server's address book \"{book.Name}\".");
            if (!dryRun) { a.ContactsBook = bookHref; accounts.Save(a); }
        }
        result.Book = bookHref;
        string Key(string href) => new Uri(server, href).AbsolutePath.TrimEnd('/');

        // ---- both sides as they are now, and as they were at the last sync
        var remote = (await dav.ListAsync(bookHref, ct)).GroupBy(c => Key(c.Href)).ToDictionary(g => g.Key, g => g.First());
        var links = index.ContactLinks(a.Id).GroupBy(l => Key(l.Href)).ToDictionary(g => g.Key, g => g.First());
        var locals = index.ListContacts().ToDictionary(c => c.Id);
        result.OnServer = remote.Count;
        result.Here = locals.Count;

        if (remote.Count == 0 && links.Count > SafeDeletes)
            return Stop(result, $"The server's address book looks empty, but {links.Count} contacts were synced with it before.");

        var deleteHere = new List<(ContactLink Link, Contact Contact)>();
        var deleteThere = new List<ContactLink>();
        var download = new List<(string Key, ContactLink? Link)>(); // link null = new from the server
        var upload = new List<(Contact Contact, ContactLink? Link)>(); // link null = new to the server
        var forget = new List<ContactLink>();
        var linkedHere = new HashSet<long>();

        foreach (var (key, link) in links)
        {
            locals.TryGetValue(link.ContactId, out var local);
            remote.TryGetValue(key, out var there);
            if (local is not null) linkedHere.Add(local.Id);
            switch (local, there)
            {
                case (null, null): forget.Add(link); break;
                case (null, not null):
                    if (there.ETag == link.ETag) deleteThere.Add(link);
                    else { forget.Add(link); download.Add((key, null)); result.Notes.Add("A contact deleted here was changed on the server meanwhile: brought back."); }
                    break;
                case (not null, null):
                    if (Hash(local) == link.Hash) deleteHere.Add((link, local));
                    else { forget.Add(link); upload.Add((local, null)); result.Notes.Add($"{local.BestName} was deleted on the server but changed here: sent again."); }
                    break;
                default:
                    var changedHere = Hash(local!) != link.Hash;
                    var changedThere = there!.ETag != link.ETag;
                    if (changedThere) download.Add((key, link));
                    else if (changedHere) upload.Add((local!, link));
                    if (changedThere && changedHere) result.Notes.Add($"{local!.BestName} was changed in both places: kept the server's copy.");
                    break;
            }
        }

        // Too many deletions at once looks like a mistake (an emptied book, a wrong server): stop.
        var limit = Math.Max(SafeDeletes, links.Count / 5);
        if (!allowManyDeletes && deleteHere.Count > limit)
            return Stop(result, $"It would delete {deleteHere.Count} contacts here because they're gone from the server.");
        if (!allowManyDeletes && deleteThere.Count > limit)
            return Stop(result, $"It would delete {deleteThere.Count} contacts on the server because they're gone here.");

        // ---- new on each side; the first sync matches people who are on both already
        var newThere = remote.Keys.Where(k => !links.ContainsKey(k)).ToList();
        download.AddRange(newThere.Select(k => (k, (ContactLink?)null)));
        var newHere = locals.Values.Where(c => !linkedHere.Contains(c.Id)).ToList();

        var cards = download.Count == 0 ? new Dictionary<string, CardData>()
            : (await dav.GetAsync(bookHref, download.Select(d => remote[d.Key].Href).ToList(), ct)).GroupBy(c => Key(c.Href)).ToDictionary(g => g.Key, g => g.First());

        var defaultBook = index.ContactBooks().OrderByDescending(b => locals.Values.Count(c => c.Book == b)).FirstOrDefault() ?? "Personal";
        var unmatched = new List<Contact>(newHere);

        foreach (var (key, link) in download)
        {
            if (!cards.TryGetValue(key, out var card)) { result.Notes.Add("A card couldn't be read from the server: " + key); continue; }
            var incoming = VCard.ParseOne(card.Card, defaultBook);
            if (link is not null)
            {
                // Changed on the server: take its fields, keep the contact (and its book) here.
                var here = locals[link.ContactId];
                Copy(incoming, here);
                result.UpdatedHere++;
                if (!dryRun) Save(here, card, key, a.Id);
                continue;
            }
            var match = Match(incoming, VCard.UidOf(card.Card), unmatched);
            if (match is not null)
            {
                unmatched.Remove(match);
                result.Matched++;
                // Same person on both sides: keep everyone's addresses and numbers, the name from here if there is one.
                var merged = Union(match, incoming);
                if (!dryRun)
                {
                    var sameAsServer = Hash(merged) == Hash(incoming);
                    if (Hash(merged) != Hash(match)) index.SaveContact(merged);
                    if (sameAsServer) Save(merged, card, key, a.Id, saveContact: false);
                    else
                    {
                        var text = VCard.Merge(card.Card, merged);
                        var etag = await dav.PutAsync(remote[key].Href, text, card.ETag, ct);
                        index.SaveContactLink(new ContactLink(a.Id, merged.Id, remote[key].Href, etag ?? "", Hash(merged), text));
                    }
                }
                continue;
            }
            result.Downloaded++;
            if (!dryRun)
            {
                incoming.SourceUid = VCard.UidOf(card.Card);
                if (incoming.SourceUid is not null && locals.Values.Any(c => c.Book == defaultBook && c.SourceUid == incoming.SourceUid)) incoming.SourceUid = null;
                Save(incoming, card, key, a.Id);
            }
        }

        foreach (var c in unmatched) upload.Add((c, null));

        // ---- send what changed here
        foreach (var (local, link) in upload)
        {
            if (link is null) result.Uploaded++; else result.UpdatedThere++;
            if (dryRun) continue;
            try
            {
                if (link is null)
                {
                    var uid = local.SourceUid is { Length: > 0 } s ? s : Guid.NewGuid().ToString();
                    if (local.SourceUid != uid) { local.SourceUid = uid; index.SaveContact(local); }
                    var href = bookHref.TrimEnd('/') + "/" + SafeName(uid) + ".vcf";
                    var text = VCard.WriteOne(local, uid);
                    var etag = await dav.PutAsync(href, text, null, ct);
                    index.SaveContactLink(new ContactLink(a.Id, local.Id, href, etag ?? "", Hash(local), text));
                }
                else
                {
                    var text = VCard.Merge(link.Card, local);
                    var etag = await dav.PutAsync(link.Href, text, link.ETag, ct);
                    index.SaveContactLink(link with { ETag = etag ?? "", Hash = Hash(local), Card = text });
                }
            }
            catch (CardDavConflictException)
            {
                result.Notes.Add($"{local.BestName} changed on the server while sending; it'll be sorted out next time.");
            }
        }

        // ---- deletions
        foreach (var link in deleteThere)
        {
            result.DeletedThere++;
            if (dryRun) continue;
            try { await dav.DeleteAsync(link.Href, link.ETag, ct); index.DeleteContactLink(a.Id, link.Href); }
            catch (CardDavConflictException) { result.Notes.Add("A contact deleted here was changed on the server meanwhile; it'll come back next time."); }
        }
        foreach (var (link, contact) in deleteHere)
        {
            result.DeletedHere++;
            if (dryRun) continue;
            index.DeleteContact(contact.Id);
            index.DeleteContactLink(a.Id, link.Href);
        }
        if (!dryRun) foreach (var link in forget) index.DeleteContactLink(a.Id, link.Href);

        // Some servers don't give the new version tag when a card is stored: read them now so the next sync isn't fooled.
        if (!dryRun && index.ContactLinks(a.Id).Any(l => l.ETag.Length == 0))
        {
            var now = (await dav.ListAsync(bookHref, ct)).ToDictionary(c => Key(c.Href), c => c.ETag);
            foreach (var l in index.ContactLinks(a.Id).Where(l => l.ETag.Length == 0))
                if (now.TryGetValue(Key(l.Href), out var e)) index.SaveContactLink(l with { ETag = e });
        }

        if (!dryRun) index.SetMeta(MetaKey(a.Id), DateTimeOffset.Now.ToString("O") + "|" + result);
        foreach (var n in result.Notes) Log?.Invoke(n);
        return result;

        void Save(Contact c, CardData card, string key, string accountId, bool saveContact = true)
        {
            if (saveContact) index.SaveContact(c);
            index.SaveContactLink(new ContactLink(accountId, c.Id, card.Href, card.ETag, Hash(c), card.Card));
        }
    }

    private ContactSyncResult Stop(ContactSyncResult result, string why)
    {
        result.Stopped = true;
        result.Notes.Add(why);
        Log?.Invoke("Contacts sync stopped: " + why);
        return result;
    }

    /// <summary>Fingerprint of the fields that sync (not the book, which is only a place here).</summary>
    public static string Hash(Contact c)
    {
        var json = JsonSerializer.Serialize(new object[]
        {
            c.DisplayName.Trim(), c.FirstName.Trim(), c.LastName.Trim(), c.Nickname.Trim(), c.Organization.Trim(), c.Notes.Trim().Replace("\r\n", "\n"),
            c.Emails.Select(e => e.Trim().ToLowerInvariant()).ToList(), c.Phones.Select(p => p.Trim()).ToList(),
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..32];
    }

    private static void Copy(Contact from, Contact to)
    {
        to.DisplayName = from.DisplayName; to.FirstName = from.FirstName; to.LastName = from.LastName; to.Nickname = from.Nickname;
        to.Organization = from.Organization; to.Notes = from.Notes; to.Emails = from.Emails.ToList(); to.Phones = from.Phones.ToList();
    }

    /// <summary>Someone already here who is clearly the same person as a card from the server.</summary>
    private static Contact? Match(Contact incoming, string? uid, List<Contact> candidates)
    {
        if (uid is not null && candidates.FirstOrDefault(c => c.SourceUid == uid) is { } byUid) return byUid;
        var name = Norm(incoming.BestName);
        var emails = incoming.Emails.Select(e => e.Trim().ToLowerInvariant()).ToHashSet();
        var phones = incoming.Phones.Select(VCard.Digits).Where(d => d.Length >= 6).ToHashSet();
        bool SharesEmail(Contact c) => c.Emails.Any(e => emails.Contains(e.Trim().ToLowerInvariant()));
        bool SharesPhone(Contact c) => c.Phones.Select(VCard.Digits).Any(d => d.Length >= 6 && (phones.Contains(d) || phones.Any(p => VCard.SameNumber(p, d))));
        return candidates.FirstOrDefault(c => Norm(c.BestName) == name && (SharesEmail(c) || SharesPhone(c)))
            ?? candidates.FirstOrDefault(c => emails.Count > 0 && SharesEmail(c))
            ?? candidates.FirstOrDefault(c => Norm(c.BestName) == name && name.Length > 0 && emails.Count == 0 && phones.Count == 0 && c.Emails.Count == 0 && c.Phones.Count == 0);
    }

    private static string Norm(string s) => string.Join(' ', s.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static Contact Union(Contact here, Contact there)
    {
        var c = new Contact
        {
            Id = here.Id, Book = here.Book, SourceUid = here.SourceUid,
            DisplayName = here.DisplayName.Length > 0 ? here.DisplayName : there.DisplayName,
            FirstName = here.FirstName.Length > 0 ? here.FirstName : there.FirstName,
            LastName = here.LastName.Length > 0 ? here.LastName : there.LastName,
            Nickname = here.Nickname.Length > 0 ? here.Nickname : there.Nickname,
            Organization = here.Organization.Length > 0 ? here.Organization : there.Organization,
            Notes = here.Notes.Length > 0 ? here.Notes : there.Notes,
            Emails = here.Emails.ToList(),
            Phones = here.Phones.ToList(),
        };
        foreach (var e in there.Emails) if (!c.Emails.Contains(e, StringComparer.OrdinalIgnoreCase)) c.Emails.Add(e);
        foreach (var p in there.Phones)
            if (!c.Phones.Any(x => VCard.Digits(x) == VCard.Digits(p) || VCard.SameNumber(VCard.Digits(x), VCard.Digits(p)))) c.Phones.Add(p);
        return c;
    }

    private static string SafeName(string uid)
    {
        var sb = new StringBuilder();
        foreach (var ch in uid) sb.Append(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '-');
        return sb.Length > 0 ? sb.ToString() : Guid.NewGuid().ToString();
    }
}
