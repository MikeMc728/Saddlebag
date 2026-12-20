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

        // The people of Glenroe (the RTE series), on made-up .example addresses.
        Add(inbox, Mail("Teasy McDaid", "teasy@mcdaids.example", "Quiz night in McDaid's, Friday", TimeSpan.FromHours(2),
            "Teams of four, twenty euro a table, all in aid of the Christmas lights. Miley says he's bringing Dinny, God help us.\n\nTeasy"), MailFlags.None);
        Add(inbox, Mail("Glenroe Cycling Club", "secretary@glenroe-cc.example", "Christmas spin: Sunday 27th, 10am", TimeSpan.FromHours(5),
            "Christmas spin, Sunday 27 December, 10am from the church car park. 40 km at an easy pace, coffee stop at the half-way mark.", ClubHtml), MailFlags.None);
        Add(inbox, Mail("Miley Byrne", "miley.byrne@mail.example", "Re: Borrowing the sheep trailer", TimeSpan.FromHours(26),
            "No bother. Call over Saturday morning and it's yours for the weekend. Mind the tailgate, it sticks.\n\nMiley"), MailFlags.Seen | MailFlags.Answered);
        Add(inbox, Mail("Glenroe Co-op", "orders@glenroe-coop.example", "Your order is ready for collection", TimeSpan.FromHours(30),
            "Your order of 10 bags of sheep nuts is ready for collection at the yard, Monday to Saturday, 9 to 5."));
        Add(inbox, Mail("Mary McDermott-Moran", "mary.moran@mail.example", "Christmas dinner plans", TimeSpan.FromDays(2.2),
            "We're doing dinner at ours this year, and Dick is carving. Can everyone bring one thing? Reply with what you'll take.\n\nMary"), MailFlags.Seen | MailFlags.Flagged);
        Add(inbox, Mail("Brightwater Energy", "bills@brightwater-energy.example", "Your December bill is ready", TimeSpan.FromDays(2.8),
            "Your bill for 1 to 30 November is ready to view in your account. Amount due: 84.12 euro, paid by direct debit on 14 December.", attach: "bill-november.pdf"));
        Add(inbox, Mail("Glenroe Veterinary", "reception@glenroe-vets.example", "Reminder: the ewes are due their dosing", TimeSpan.FromDays(3.5),
            "Just a reminder that the ewes are due their winter dosing. Reply to this email or ring us to book a visit."));
        Add(inbox, Mail("Dick Moran", "dick.moran@moran-solicitors.example", "Re: The boundary at the top field", TimeSpan.FromDays(4.3),
            "Sam,\n\nI've looked at the folio. The boundary runs along the ditch, not the fence, so the strip is yours. Map attached.\n\nRegards,\nDick Moran\nSolicitor", attach: "boundary-map.pdf"), MailFlags.Seen | MailFlags.Flagged);
        Add(inbox, Mail("Glenroe Library", "noreply@glenroe-library.example", "Books due back on 2 January", TimeSpan.FromDays(5.1),
            "Two items on your card are due back on 2 January. You can renew them online."));
        Add(inbox, Mail("Dinny Byrne", "dinny.byrne@mail.example", "A business opportunity (strictly between ourselves)", TimeSpan.FromDays(6.4),
            "Sam, a once-in-a-lifetime chance has come my way and I'm letting you in on it, being family. Say nothing to Miley.\n\nDinny"));
        Add(inbox, Mail("Fr Tim Devereux", "newsletter@glenroe-parish.example", "Parish newsletter: Christmas Masses", TimeSpan.FromDays(7.6),
            "Christmas Masses: Christmas Eve at 6pm and midnight, Christmas Day at 10am. The choir thanks everyone who came to the carol service."));
        Add(inbox, Mail("Glenroe Mart", "sales@glenroe-mart.example", "Sheep sale this Thursday", TimeSpan.FromDays(9.2),
            "Our last sheep sale of the year is this Thursday at 11am. Entries close Wednesday at 5pm."));

        Add(sent, Mail("Sam Byrne", home.Email, "Borrowing the sheep trailer", TimeSpan.FromHours(28),
            "Hi Miley, any chance I could borrow the sheep trailer this weekend?", to: new MailboxAddress("Miley Byrne", "miley.byrne@mail.example")));
        Add(sent, Mail("Sam Byrne", home.Email, "Re: Christmas dinner plans", TimeSpan.FromDays(2),
            "Put us down for dessert!", to: new MailboxAddress("Mary McDermott-Moran", "mary.moran@mail.example")));
        Add(archive, Mail("Biddy Byrne", "biddy.byrne@mail.example", "Walk up the hill on Saturday?", TimeSpan.FromDays(12), "Fancy a walk up the hill on Saturday if it's dry?"));
        Add(receipts, Mail("Glenroe Co-op", "orders@glenroe-coop.example", "Thanks for your order", TimeSpan.FromDays(3), "Thanks for your order. We'll email you when it's ready to collect."));

        var wme = new MailboxAddress("Sam Byrne", work.Email);
        Add(winbox, Mail("Stephen Brennan", "stephen@brennans.example", "Logo drafts: v3 looks great", TimeSpan.FromHours(4),
            "Love the third one. Could we try it in the darker green?", to: wme), MailFlags.None);
        Add(winbox, Mail("Teasy McDaid", "teasy@mcdaids.example", "Re: Menu boards for McDaid's", TimeSpan.FromDays(1.5),
            "They're up on the wall and they look only massive. Invoice paid today.", to: wme));
        Add(winbox, Mail("Stephen Brennan", "stephen@brennans.example", "Meeting moved to Tuesday", TimeSpan.FromDays(3.2),
            "Can we move Monday's meeting to Tuesday, same time?", to: wme));

        // People you've written to, so "People" in the inbox has them (newsletters, the mart and the parish stay in "Other").
        index.AddWrittenTo(["miley.byrne@mail.example", "biddy.byrne@mail.example", "mary.moran@mail.example", "dick.moran@moran-solicitors.example",
            "dinny.byrne@mail.example", "teasy@mcdaids.example", "stephen@brennans.example"]);
        index.SaveContact(new Contact { DisplayName = "Biddy Byrne", Emails = ["biddy.byrne@mail.example"] });
        index.SaveContact(new Contact { DisplayName = "Miley Byrne", Emails = ["miley.byrne@mail.example"] });
        index.SaveContact(new Contact { DisplayName = "Dinny Byrne", Emails = ["dinny.byrne@mail.example"] });
        Console.WriteLine($"Demo mail written to {AppPaths.DataRoot}: 2 accounts, {uid - 1} messages.");
    }

    private const string ClubHtml = """
        <div style="font-family:Segoe UI,Arial,sans-serif;max-width:560px;margin:0 auto;color:#1f2933">
          <div style="background:#0f766e;color:#fff;padding:22px 26px;border-radius:10px 10px 0 0">
            <div style="font-size:13px;letter-spacing:1px;text-transform:uppercase;opacity:.85">Glenroe Cycling Club</div>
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
            <p><a href="https://glenroe-cc.example/rsvp" style="display:inline-block;background:#0f766e;color:#fff;text-decoration:none;padding:10px 18px;border-radius:6px">I'll be there</a></p>
            <p style="margin-bottom:0">Happy Christmas,<br>Biddy, club secretary</p>
          </div>
        </div>
        """;
}
