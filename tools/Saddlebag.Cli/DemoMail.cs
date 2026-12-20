using MimeKit;
using Saddlebag.Core;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Storage;

/// <summary>
/// Made-up mail for screenshots: two offline accounts with invented people and companies (all on the reserved
/// .example domain). Only ever writes into a throwaway data folder given with SADDLEBAG_DATA.
/// </summary>
internal static class DemoMail
{
    public static void Seed(AccountStore accounts, BlobStore blobs, MailIndex index)
    {
        if (Environment.GetEnvironmentVariable("SADDLEBAG_DATA") is not { Length: > 0 })
            throw new InvalidOperationException("demo-seed only runs in a throwaway data folder: set SADDLEBAG_DATA first.");
        if (accounts.All.Count > 0) throw new InvalidOperationException($"{AppPaths.DataRoot} already has accounts; use an empty folder.");

        var now = DateTimeOffset.Now;
        var home = new AccountConfig { Kind = AccountKind.Local, Name = "Home", Email = "sam.byrne@byrne.example", FullName = "Sam Byrne" };
        var work = new AccountConfig { Kind = AccountKind.Local, Name = "Studio", Email = "sam@byrne-design.example", FullName = "Sam Byrne" };
        accounts.Save(home);
        accounts.Save(work);

        uint uid = 1;
        long Folder(AccountConfig a, string path, string? role) => index.UpsertFolder(a.Id, path, path, "/", role, true);
        void Add(long folder, MimeMessage m, MailFlags flags = MailFlags.Seen)
        {
            using var ms = new MemoryStream();
            m.WriteTo(ms);
            var raw = ms.ToArray();
            index.AddMessage(blobs.Put(raw), raw.Length, MessageParser.Parse(m), null, null, folder, uid++, null, flags);
        }

        var inbox = Folder(home, "INBOX", FolderRoles.Inbox);
        var sent = Folder(home, "Sent", FolderRoles.Sent);
        Folder(home, "Drafts", FolderRoles.Drafts);
        var archive = Folder(home, "Archive", FolderRoles.Archive);
        Folder(home, "Trash", FolderRoles.Trash);
        var receipts = Folder(home, "Receipts", null);
        var winbox = Folder(work, "INBOX", FolderRoles.Inbox);
        Folder(work, "Sent", FolderRoles.Sent);
        Folder(work, "Trash", FolderRoles.Trash);

        var me = new MailboxAddress("Sam Byrne", home.Email);
        MimeMessage Mail(string fromName, string from, string subject, TimeSpan ago, string text, string? html = null, MailboxAddress? to = null, string? attach = null)
        {
            var m = new MimeMessage { Subject = subject, Date = now - ago };
            m.From.Add(new MailboxAddress(fromName, from));
            m.To.Add(to ?? me);
            var b = new BodyBuilder { TextBody = text, HtmlBody = html };
            if (attach is not null) b.Attachments.Add(attach, System.Text.Encoding.UTF8.GetBytes("demo attachment"), ContentType.Parse(attach.EndsWith(".pdf") ? "application/pdf" : "image/jpeg"));
            m.Body = b.ToMessageBody();
            return m;
        }

        Add(inbox, Mail("Aoife Kelly", "aoife.kelly@mail.example", "Photos from Saturday", TimeSpan.FromHours(2),
            "Hi Sam,\n\nHere are the best ones from the harbour walk. The one of the boats came out really well.\n\nAoife", attach: "harbour-walk.jpg"), MailFlags.None);
        Add(inbox, Mail("Glenmore Cycling Club", "secretary@glenmore-cc.example", "Christmas spin: Sunday 27th, 10am", TimeSpan.FromHours(5),
            "Christmas spin, Sunday 27 December, 10am from the church car park. 40 km at an easy pace, coffee stop at the half-way mark.", ClubHtml), MailFlags.None);
        Add(inbox, Mail("Conor Walsh", "conor.walsh@mail.example", "Re: Borrowing the trailer", TimeSpan.FromHours(26),
            "No problem at all, call over Saturday morning and it's yours for the weekend.\n\nConor"), MailFlags.Seen | MailFlags.Answered);
        Add(inbox, Mail("Riverside Books", "orders@riverside-books.example", "Your order has shipped", TimeSpan.FromHours(30),
            "Good news: your order RB-20417 is on its way and should arrive in 2 to 3 working days."));
        Add(inbox, Mail("Niamh O'Brien", "niamh.obrien@mail.example", "Christmas dinner plans", TimeSpan.FromDays(2.2),
            "Hi all,\n\nWe're doing dinner at ours this year. Can everyone bring one thing? I've put a list together, reply with what you'll take.\n\nNiamh"), MailFlags.Seen | MailFlags.Flagged);
        Add(inbox, Mail("Brightwater Energy", "bills@brightwater-energy.example", "Your December bill is ready", TimeSpan.FromDays(2.8),
            "Your bill for 1 to 30 November is ready to view in your account. Amount due: €84.12, paid by direct debit on 14 December.", attach: "bill-november.pdf"));
        Add(inbox, Mail("Hillside Vets", "reception@hillside-vets.example", "Reminder: Bran's booster is due", TimeSpan.FromDays(3.5),
            "Bran is due his yearly booster this month. Reply to this email or ring us to book a time."));
        Add(inbox, Mail("Pat Byrne", "pat.byrne@mail.example", "Old photos from the attic", TimeSpan.FromDays(4.3),
            "Found a box of these when clearing out. Some of you as a small lad on the bike!\n\nDad", attach: "attic-photos.jpg"), MailFlags.Seen | MailFlags.Flagged);
        Add(inbox, Mail("Glenmore Library", "noreply@glenmore-library.example", "Books due back on 2 January", TimeSpan.FromDays(5.1),
            "Two items on your card are due back on 2 January. You can renew them online."));
        Add(inbox, Mail("Tom Murphy", "tom.murphy@mail.example", "Five-a-side on Thursday?", TimeSpan.FromDays(6.4),
            "Are you in for Thursday? We're one short."));
        Add(inbox, Mail("Coastal Kayak Hire", "hello@coastal-kayak.example", "Gift vouchers for Christmas", TimeSpan.FromDays(7.6),
            "Give the gift of a morning on the water. Vouchers from €40, valid for a year."));
        Add(inbox, Mail("Mary Murphy", "mary.murphy@mail.example", "The recipe you asked for", TimeSpan.FromDays(9.2),
            "Here it is! The secret is a spoon of marmalade in the glaze.\n\nMary"));

        Add(sent, Mail("Sam Byrne", home.Email, "Borrowing the trailer", TimeSpan.FromHours(28),
            "Hi Conor, any chance I could borrow the trailer this weekend?", to: new MailboxAddress("Conor Walsh", "conor.walsh@mail.example")));
        Add(sent, Mail("Sam Byrne", home.Email, "Re: Christmas dinner plans", TimeSpan.FromDays(2),
            "Put us down for dessert!", to: new MailboxAddress("Niamh O'Brien", "niamh.obrien@mail.example")));
        Add(archive, Mail("Aoife Kelly", "aoife.kelly@mail.example", "Harbour walk this Saturday?", TimeSpan.FromDays(12), "Fancy the harbour walk on Saturday if it's dry?"));
        Add(receipts, Mail("Riverside Books", "orders@riverside-books.example", "Thanks for your order RB-20417", TimeSpan.FromDays(3), "Thanks for your order. We'll email you when it ships."));

        var wme = new MailboxAddress("Sam Byrne", work.Email);
        Add(winbox, Mail("Lisa Grant", "lisa@harbourcafe.example", "Logo drafts: v3 looks great", TimeSpan.FromHours(4),
            "Love the third one. Could we try it in the darker green?", to: wme), MailFlags.None);
        Add(winbox, Mail("Accounts", "accounts@harbourcafe.example", "Invoice 2026-118 paid", TimeSpan.FromDays(1.5), "Payment sent today. Thanks!", to: wme));
        Add(winbox, Mail("David Lynch", "david@lynchbuilders.example", "Meeting moved to Tuesday", TimeSpan.FromDays(3.2),
            "Can we move Monday's meeting to Tuesday, same time?", to: wme));

        // People you've written to, so "People" in the inbox has someone in it, and a couple of contacts.
        index.AddWrittenTo(["conor.walsh@mail.example", "niamh.obrien@mail.example", "aoife.kelly@mail.example", "pat.byrne@mail.example",
            "tom.murphy@mail.example", "mary.murphy@mail.example", "lisa@harbourcafe.example", "david@lynchbuilders.example"]);
        index.SaveContact(new Contact { DisplayName = "Aoife Kelly", Emails = ["aoife.kelly@mail.example"] });
        index.SaveContact(new Contact { DisplayName = "Pat Byrne", Nickname = "Dad", Emails = ["pat.byrne@mail.example"] });
        Console.WriteLine($"Demo mail written to {AppPaths.DataRoot}: 2 accounts, {uid - 1} messages.");
    }

    private const string ClubHtml = """
        <div style="font-family:Segoe UI,Arial,sans-serif;max-width:560px;margin:0 auto;color:#1f2933">
          <div style="background:#0f766e;color:#fff;padding:22px 26px;border-radius:10px 10px 0 0">
            <div style="font-size:13px;letter-spacing:1px;text-transform:uppercase;opacity:.85">Glenmore Cycling Club</div>
            <div style="font-size:26px;font-weight:600;margin-top:4px">Christmas spin</div>
          </div>
          <div style="border:1px solid #d9e2ec;border-top:0;padding:22px 26px;border-radius:0 0 10px 10px">
            <p style="margin-top:0">Hi all,</p>
            <p>Our last spin of the year is on <b>Sunday 27 December</b>. Santa hats encouraged, mince pies guaranteed.</p>
            <table style="border-collapse:collapse;margin:16px 0;font-size:15px">
              <tr><td style="padding:6px 18px 6px 0;color:#627d98">Meet</td><td style="padding:6px 0">10am, church car park</td></tr>
              <tr><td style="padding:6px 18px 6px 0;color:#627d98">Route</td><td style="padding:6px 0">40 km loop by the coast road</td></tr>
              <tr><td style="padding:6px 18px 6px 0;color:#627d98">Pace</td><td style="padding:6px 0">Easy, nobody left behind</td></tr>
              <tr><td style="padding:6px 18px 6px 0;color:#627d98">Coffee</td><td style="padding:6px 0">Half-way, at the pier caf&eacute;</td></tr>
            </table>
            <p><a href="https://glenmore-cc.example/rsvp" style="display:inline-block;background:#0f766e;color:#fff;text-decoration:none;padding:10px 18px;border-radius:6px">I'll be there</a></p>
            <p style="margin-bottom:0">Happy Christmas,<br>Ciara, club secretary</p>
          </div>
        </div>
        """;
}
