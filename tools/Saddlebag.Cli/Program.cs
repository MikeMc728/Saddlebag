using System.Diagnostics;
using Saddlebag.Core;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Import;
using Saddlebag.Core.Rules;
using Saddlebag.Core.Security;
using Saddlebag.Core.Storage;
using Saddlebag.Core.Sync;

// Saddlebag command-line tool: for testing and troubleshooting without the GUI.
// Never prints passwords.

// Release signing (tools/release.ps1): before anything opens the data folder.
if (args is ["release-keygen", var keyOut])
{
    if (File.Exists(keyOut)) { Console.Error.WriteLine($"{keyOut} exists already; not overwritten."); return 1; }
    var (pem, pub) = ReleaseSignature.NewKey();
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(keyOut))!);
    File.WriteAllText(keyOut, pem);
    Console.WriteLine($"Private key written to {keyOut}: keep it secret and back it up.");
    Console.WriteLine($"Public key (Updater.ReleaseKey): {pub}");
    return 0;
}
if (args is ["release-sign", var toSign, var keyFile])
{
    var pem = File.ReadAllText(keyFile);
    string sig;
    using (var f = File.OpenRead(toSign)) sig = ReleaseSignature.Sign(f, pem);
    File.WriteAllText(toSign + ".sig", sig);
    using (var f = File.OpenRead(toSign))
        if (!ReleaseSignature.Verify(f, sig, ReleaseSignature.PublicKeyOf(pem))) { Console.Error.WriteLine("Signature didn't verify"); return 1; }
    Console.WriteLine($"Signed: {toSign}.sig (public key {ReleaseSignature.PublicKeyOf(pem)})");
    return 0;
}
if (args is ["release-verify", var toCheck, var pubKey])
{
    using var f = File.OpenRead(toCheck);
    var ok = ReleaseSignature.Verify(f, File.ReadAllText(toCheck + ".sig"), pubKey);
    Console.WriteLine(ok ? "Signature OK" : "Signature BAD");
    return ok ? 0 : 1;
}

var accounts = new AccountStore();
var creds = new CredentialStore();
var blobs = new BlobStore();
var index = new MailIndex();
var actions = new MailActions(accounts, creds, blobs, index);

var cmd = args.FirstOrDefault() ?? "help";
var rest = args.Skip(1).ToArray();
string? Opt(string name) { var i = Array.IndexOf(rest, name); return i >= 0 && i + 1 < rest.Length ? rest[i + 1] : null; }

AccountConfig FindAccount(string? nameOrEmail) =>
    accounts.All.FirstOrDefault(a => string.Equals(a.Name, nameOrEmail, StringComparison.OrdinalIgnoreCase)
                                  || string.Equals(a.Email, nameOrEmail, StringComparison.OrdinalIgnoreCase))
    ?? throw new ArgumentException($"No account '{nameOrEmail}'. Accounts: {string.Join(", ", accounts.All.Select(a => a.Name))}");

switch (cmd)
{
    case "where":
        Console.WriteLine($"Data folder: {AppPaths.DataRoot}");
        break;

    case "tb-analyze":
    case "tb-import":
    {
        var profile = ThunderbirdImporter.FindProfiles().FirstOrDefault()
                      ?? throw new InvalidOperationException("No Thunderbird profile found");
        Console.WriteLine($"Profile: {profile.Name} ({profile.Path})");
        var plan = ThunderbirdImporter.Analyze(profile, Opt("--primary") ?? "");
        if (plan.NeedsPrimaryPassword) Console.WriteLine("Saved passwords are locked by a primary password (use --primary).");
        if (plan.PasswordError is not null) Console.WriteLine($"Password read error: {plan.PasswordError}");
        foreach (var a in plan.Accounts)
        {
            var acc = a.Account;
            Console.WriteLine($"  Account '{acc.Name}' {acc.Email}");
            Console.WriteLine($"    IMAP {acc.Imap?.Host}:{acc.Imap?.Port} {acc.Imap?.Security}  password: {(a.ImapPassword is null ? "missing" : "found")}");
            if (acc.Smtp is not null)
                Console.WriteLine($"    SMTP {acc.Smtp.Host}:{acc.Smtp.Port} {acc.Smtp.Security}  password: {(a.SmtpPassword is null ? "missing" : "found")}");
            Console.WriteLine($"    signature: {(acc.Signature.Length > 0 ? "yes" : "no")}");
            foreach (var n in a.Notes) Console.WriteLine($"    note: {n}");
        }
        foreach (var b in plan.Books)
            Console.WriteLine($"  Book '{b.Name}': {b.Count} {(b.IsCollected ? "collected addresses" : "contacts")}");

        if (cmd == "tb-import")
        {
            // --only a@x,b@y : just these accounts.  --no-books : leave address books out.
            if (Opt("--only") is { } only)
            {
                var wanted = only.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                foreach (var a in plan.Accounts)
                    a.Selected = wanted.Contains(a.Account.Email, StringComparer.OrdinalIgnoreCase);
            }
            if (rest.Contains("--no-books"))
                foreach (var b in plan.Books) b.Selected = false;
            var r = ThunderbirdImporter.Apply(plan, accounts, creds, index);
            Console.WriteLine($"Imported {r.Accounts} accounts, {r.Contacts} contacts, {r.Collected} collected addresses.");
            if (r.AlreadyThere is { Count: > 0 })
                Console.WriteLine($"Already set up (another host), left alone: {string.Join(", ", r.AlreadyThere)}");
        }
        break;
    }

    case "accounts":
        foreach (var a in accounts.All)
            Console.WriteLine($"{a.Name,-14} {a.Email,-32} imap:{(creds.Get(CredentialStore.ImapKey(a.Id)) is null ? "no password" : "ok")}  {a.Imap?.Host}");
        break;

    case "demo-seed":
        // demo-seed : made-up mail for screenshots, into the (empty, throwaway) SADDLEBAG_DATA folder.
        DemoMail.Seed(accounts, blobs, index);
        break;
    case "ms-smtp-try":
    {
        // ms-smtp-try <account> : with the account's Microsoft token, try logging in to sending servers under each name
        // (sign-in name, mailbox address). Logs in only; sends nothing.
        var a = FindAccount(rest.FirstOrDefault());
        var token = await MicrosoftAuth.GetAccessTokenAsync(a.Imap!.UserName ?? a.Email, CancellationToken.None);
        foreach (var host in new[] { "smtp.office365.com", "smtp-mail.outlook.com" })
        foreach (var user in new[] { a.Imap.UserName ?? a.Email, a.Email }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                using var smtp = new MailKit.Net.Smtp.SmtpClient();
                await smtp.ConnectAsync(host, 587, MailKit.Security.SecureSocketOptions.StartTls);
                await smtp.AuthenticateAsync(new MailKit.Security.SaslMechanismOAuth2(user, token));
                Console.WriteLine($"OK    {host} as {user}");
                await smtp.DisconnectAsync(true);
            }
            catch (Exception ex) { Console.WriteLine($"FAIL  {host} as {user}: {ex.Message.Split('\n')[0]}"); }
        }
        break;
    }
    case "quota":
    {
        // quota [account] : how full each mailbox is, as its server reports it (IMAP QUOTA)
        var targets = rest.Length > 0 ? [FindAccount(rest[0])] : accounts.All.Where(x => x.Enabled && x.Kind == AccountKind.Imap).ToList();
        foreach (var a in targets)
        {
            try
            {
                using var client = await ImapConnector.ConnectImapAsync(a, creds, CancellationToken.None);
                if (!client.Capabilities.Contains(MailKit.Net.Imap.ImapCapability.Quota)) { Console.WriteLine($"{a.Name,-18} server doesn't report mailbox size"); continue; }
                var q = await client.Inbox.GetQuotaAsync();
                var mq = Saddlebag.Core.Sync.MailboxQuota.FromKilobytes((long?)q.CurrentStorageSize, (long?)q.StorageLimit);
                Console.WriteLine($"{a.Name,-18} {(mq is null ? "no limit" : mq.Describe())}{(mq?.Warning is { Length: > 0 } w ? "   <- " + w : "")}");
                await client.DisconnectAsync(true);
            }
            catch (Exception ex) { Console.WriteLine($"{a.Name,-18} FAIL: {ex.Message.Split('\n')[0]}"); }
        }
        break;
    }
    case "test":
    {
        var a = FindAccount(rest.FirstOrDefault());
        Console.WriteLine(await ImapConnector.TestAsync(a, creds, CancellationToken.None));
        break;
    }

    case "sync":
    {
        var targets = rest.Length > 0 && !rest[0].StartsWith("--") ? [FindAccount(rest[0])] : accounts.All.Where(a => a.Enabled).ToList();
        foreach (var a in targets)
        {
            var sw = Stopwatch.StartNew();
            var syncer = new ImapSyncer(a, creds, blobs, index);
            if (int.TryParse(Opt("--max"), out var max)) syncer.MaxNewPerFolder = max;
            if (Opt("--folder") is { } only) syncer.OnlyFolders = [only];
            string last = "";
            var progress = new Progress<SyncProgress>(p =>
            {
                var line = p.Message ?? $"{p.Folder}: {p.Done}/{p.Total}";
                if (line != last && (p.Message is not null || p.Done == p.Total || p.Done % 200 == 0)) Console.WriteLine($"  [{a.Name}] {line}");
                last = line;
            });
            try
            {
                var r = await syncer.SyncAsync(progress, CancellationToken.None);
                Console.WriteLine($"[{a.Name}] done in {sw.Elapsed:mm\\:ss}: {r.NewMessages} new, {r.Removed} removed");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[{a.Name}] FAILED: {ex.GetType().Name}: {ex.Message}");
            }
        }
        var (m, l) = index.Stats();
        Console.WriteLine($"Index: {m} messages, {l} folder entries");
        break;
    }

    case "account-remove":
    {
        var a = accounts.Get(rest[0]) ?? throw new ArgumentException("No account with id " + rest[0]);
        accounts.Remove(a.Id);
        creds.RemoveAccount(a.Id);
        index.DeleteAccountData(a.Id);
        Console.WriteLine($"Removed {a.Name} ({a.Email}) {a.Id}");
        break;
    }

    case "aliases":
    {
        var a = accounts.Get(rest[0]) ?? throw new ArgumentException("No account with id " + rest[0]);
        a.Aliases = rest.Skip(1).ToList();
        accounts.Save(a);
        Console.WriteLine($"{a.Name} ({a.Email}) aliases: {string.Join(", ", a.Aliases)}");
        break;
    }

    case "usage":
    {
        // usage <address...> : how much mail was sent from / received at each address (all accounts)
        using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={AppPaths.IndexDb};Mode=ReadOnly");
        c.Open();
        foreach (var addr in rest)
        {
            using var q = c.CreateCommand();
            q.CommandText = """
                SELECT
                  SUM(from_addr = $a COLLATE NOCASE),
                  MAX(CASE WHEN from_addr = $a COLLATE NOCASE THEN date END),
                  SUM(to_text LIKE $like OR cc_text LIKE $like),
                  MAX(CASE WHEN to_text LIKE $like OR cc_text LIKE $like THEN date END)
                FROM messages
                """;
            q.Parameters.AddWithValue("$a", addr);
            q.Parameters.AddWithValue("$like", "%" + addr + "%");
            using var r = q.ExecuteReader();
            r.Read();
            string D(int i) => r.IsDBNull(i) ? "never" : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(i)).ToLocalTime().ToString("d MMM yyyy");
            long N(int i) => r.IsDBNull(i) ? 0 : r.GetInt64(i);
            Console.WriteLine($"{addr,-26} sent from: {N(0),5} (last {D(1)})   received at: {N(2),5} (last {D(3)})");
        }
        break;
    }

    case "sent-to":
    {
        // sent-to <address> : every message received at an address (To/Cc), newest first
        using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={AppPaths.IndexDb};Mode=ReadOnly");
        c.Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT date, from_name, from_addr, subject FROM messages WHERE to_text LIKE $like OR cc_text LIKE $like ORDER BY date DESC";
        q.Parameters.AddWithValue("$like", "%" + rest[0] + "%");
        using var r = q.ExecuteReader();
        while (r.Read())
            Console.WriteLine($"{DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)).ToLocalTime():yyyy-MM-dd}\t{r.GetString(2)}\t{r.GetString(1)}\t{r.GetString(3)}");
        break;
    }

    case "redate":
    {
        // Repair dates of messages that had no Date header (from the newest Received line).
        var known = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var n = index.RepairMissingDates(blobs, known, new Progress<string>(Console.WriteLine));
        Console.WriteLine($"Fixed the date of {n:N0} messages");
        break;
    }

    case "folder-test":
    {
        // Creates, renames and deletes an empty test folder (checks folder management against a real server).
        var a = FindAccount(rest[0]);
        await actions.CreateFolderAsync(a, null, "Saddlebag-test");
        var f = index.FindFolder(a.Id, index.GetFolders(a.Id).First(x => x.Name == "Saddlebag-test").Path)!;
        Console.WriteLine($"created  {f.Path}");
        await actions.RenameFolderAsync(a, f, "Saddlebag-test2");
        var g = index.GetFolders(a.Id).First(x => x.Name == "Saddlebag-test2");
        Console.WriteLine($"renamed  {f.Path} -> {g.Path} (same id: {g.Id == f.Id})");
        await actions.DeleteFolderAsync(a, g);
        Console.WriteLine($"deleted  {g.Path}; still in index: {index.GetFolders(a.Id).Any(x => x.Name.StartsWith("Saddlebag-test"))}");
        break;
    }

    case "rules-tb":
    {
        // rules-tb <account> : import that account's Thunderbird filters as rules
        var a = FindAccount(rest[0]);
        var profile = ThunderbirdImporter.FindProfiles().First();
        var found = ThunderbirdFilters.Load(ThunderbirdFilters.FileFor(profile.Path, a.Imap!.Host));
        Console.WriteLine($"{found.Count} Thunderbird filters, {ThunderbirdImporter.AddRules(a.Id, found)} added");
        foreach (var r in RuleSet.Load(a.Id).Rules) Console.WriteLine($"  [{(r.Enabled ? "on " : "off")}] {r.Name}: {r.Summary}");
        break;
    }

    case "rules-script":
    {
        var a = FindAccount(rest[0]);
        Console.WriteLine(SieveWriter.Write(RuleSet.Load(a.Id).Rules, index.FindFolderByRole(a.Id, FolderRoles.Trash)?.Path ?? "Trash"));
        break;
    }

    case "rules-check":
    {
        // rules-check <account> [sieve address] : connect to the rules server and have it compile the script (changes nothing)
        var a = FindAccount(rest[0]);
        var set = RuleSet.Load(a.Id);
        if (rest.Length > 1) set.SieveAddress = rest[1];
        var rs = new RulesService(accounts, creds, index, blobs, actions);
        Console.WriteLine("server: " + await rs.ProbeAsync(a, set, CancellationToken.None));
        await using var s = await rs.ConnectAsync(a, set, CancellationToken.None);
        var script = SieveWriter.Write(set.Rules, index.FindFolderByRole(a.Id, FolderRoles.Trash)?.Path ?? "Trash");
        Console.WriteLine("check: " + (await s.CheckScriptAsync(script, CancellationToken.None) ?? "OK, the server accepts the script"));
        break;
    }

    case "rules-live":
    {
        // rules-live <account> : show the scripts on the rules server and whether the active one matches this PC's rules (changes nothing)
        var a = FindAccount(rest[0]);
        var set = RuleSet.Load(a.Id);
        var rs = new RulesService(accounts, creds, index, blobs, actions);
        await using var s = await rs.ConnectAsync(a, set, CancellationToken.None);
        foreach (var sc in await s.ListScriptsAsync(CancellationToken.None))
        {
            var text = await s.GetScriptAsync(sc.Name, CancellationToken.None);
            Console.WriteLine($"--- {sc.Name}{(sc.Active ? " (active)" : "")}, {text.Length} chars");
            if (sc.Name == SieveWriter.ScriptName)
            {
                var mine = SieveWriter.Write(set.Rules, index.FindFolderByRole(a.Id, FolderRoles.Trash)?.Path ?? "Trash", set.IncludeScript);
                Console.WriteLine(Norm(text) == Norm(mine) ? "    same as this PC's rules" : "    DIFFERENT from this PC's rules:\n" + text);
            }
        }
        static string Norm(string x) => x.Replace("\r\n", "\n").Trim();
        break;
    }

    case "folder-create":
    {
        // folder-create <account> <name> [under-inbox] : makes a folder on the server (top level, or inside the inbox)
        var a = FindAccount(rest[0]);
        var parent = rest.Length > 2 && rest[2] == "under-inbox" ? index.FindFolderByRole(a.Id, FolderRoles.Inbox) : null;
        await actions.CreateFolderAsync(a, parent, rest[1]);
        Console.WriteLine("created: " + string.Join(", ", index.GetFolders(a.Id).Where(f => f.Name == rest[1]).Select(f => f.Path)));
        break;
    }

    case "move-matching":
    {
        // move-matching <account> <from folder path> <to folder path> <sender contains> <subject contains> [--read] [--go]
        // Lists what would move; only moves (and marks read with --read) when --go is given.
        var a = FindAccount(rest[0]);
        var src = index.FindFolder(a.Id, rest[1]) ?? throw new ArgumentException("No folder " + rest[1]);
        var dest = index.FindFolder(a.Id, rest[2]) ?? throw new ArgumentException("No folder " + rest[2]);
        var rows = index.ListFolder(src.Id)
            .Where(r => r.FromAddress.Contains(rest[3], StringComparison.OrdinalIgnoreCase) && r.Subject.Contains(rest[4], StringComparison.OrdinalIgnoreCase))
            .ToList();
        Console.WriteLine($"{rows.Count} in {src.Path} from *{rest[3]}* with \"{rest[4]}\" in the subject -> {dest.Path}");
        foreach (var r in rows.Take(5)) Console.WriteLine($"  {r.Date:yyyy-MM-dd} {r.Subject}");
        if (!rest.Contains("--go") || rows.Count == 0) break;
        if (rest.Contains("--read")) await actions.SetFlagsAsync(rows.Where(r => !r.Flags.HasFlag(MailFlags.Seen)).ToList(), MailFlags.Seen, true);
        var moved = await actions.MoveAsync(rows, dest);
        Console.WriteLine($"moved {moved.Count}");
        break;
    }

    case "contacts-sync":
    {
        // contacts-sync <account> [--dry] [--force] [--server URL] [--connect HOST] [--user U --password P] [--book HREF] [--books]
        // Two-way sync of the contacts with the account's contacts server. --dry only reports what it would do.
        // --server/--connect/--user/--password/--book override the account's settings for this run only (testing).
        var a = FindAccount(rest[0]);
        string? COpt(string name) { var i = Array.IndexOf(rest, name); return i >= 0 && i + 1 < rest.Length ? rest[i + 1] : null; }
        var run = new Saddlebag.Core.Accounts.AccountConfig
        {
            Id = a.Id, Email = a.Email, Name = a.Name, Imap = a.Imap,
            ContactsServer = COpt("--server") ?? a.ContactsServer,
            ContactsConnectTo = COpt("--connect") ?? a.ContactsConnectTo,
            ContactsBook = COpt("--book") ?? (COpt("--server") is null ? a.ContactsBook : null),
        };
        var store = new CredentialStore();
        if (COpt("--user") is { } u) run.Imap = new ServerConfig { Host = a.Imap?.Host ?? "", UserName = u };
        if (COpt("--password") is { } pw)
        {
            // A password given here is used for this run only: keep it out of the real secrets file.
            store = new CredentialStore(Path.Combine(Path.GetTempPath(), "saddlebag-test-secrets-" + Environment.ProcessId + ".json"));
            store.Set(CredentialStore.ImapKey(a.Id), pw);
        }
        if (rest.Contains("--books"))
        {
            using var dav = new Saddlebag.Core.Contacts.CardDavClient(new Uri(run.ContactsServer!), run.Imap?.UserName ?? a.Email,
                store.Get(CredentialStore.ImapKey(a.Id))!, run.ContactsConnectTo);
            foreach (var b in await dav.FindAddressBooksAsync(CancellationToken.None))
                Console.WriteLine($"book: {b.Name}  {b.Href}  cards={(await dav.ListAsync(b.Href, CancellationToken.None)).Count}");
            break;
        }
        var sync = new Saddlebag.Core.Contacts.ContactSync(new AccountStore(Path.Combine(Path.GetTempPath(), "saddlebag-cli-accounts-" + Environment.ProcessId + ".json")), store, index)
        {
            Log = s => Console.WriteLine("  note: " + s),
        };
        var res = await sync.SyncAsync(run, rest.Contains("--dry"), CancellationToken.None, allowManyDeletes: rest.Contains("--force"));
        Console.WriteLine(res);
        Console.WriteLine($"book: {res.Book}");
        break;
    }

    case "rules-deploy":
    {
        // rules-deploy <account> : upload this PC's rules and make them active (same as Save & apply in the Rules window).
        // Never replaces another active script.
        var a = FindAccount(rest[0]);
        var set = RuleSet.Load(a.Id);
        var rs = new RulesService(accounts, creds, index, blobs, actions);
        var r = await rs.DeployAsync(a, set, replaceOther: false, CancellationToken.None);
        Console.WriteLine(r.Done ? r.Message : $"Not done: {r.Message} (another active script: {r.OtherActiveScript})");
        break;
    }

    case "phish-scan":
    {
        // phish-scan [max examples per kind] : runs the phishing checks over all received mail and summarises what they flag
        var perKind = rest.Length > 0 ? int.Parse(rest[0]) : 5;
        var known = index.KnownSenderDomains();
        var own = accounts.All.SelectMany(a => a.AllAddresses).ToList();
        var check = new MailCheck(() => own, () => known);
        var seen = new HashSet<long>();
        var kinds = new Dictionary<string, List<string>>();
        int total = 0, flagged = 0, noAuth = 0;
        foreach (var f in index.GetFolders().Where(f => f.Role is not (FolderRoles.Sent or FolderRoles.Drafts or FolderRoles.All or FolderRoles.Important)))
        foreach (var r in index.ListFolder(f.Id))
        {
            if (!seen.Add(r.Id)) continue;
            MimeKit.MimeMessage m;
            try { m = MessageParser.Load(blobs.Read(r.Blob)); } catch { continue; }
            total++;
            if (!MailCheck.ReadAuth(m).Present) noAuth++;
            var found = check.Analyze(m);
            if (found.Count == 0) continue;
            flagged++;
            foreach (var x in found)
            {
                var gist = System.Text.RegularExpressions.Regex.Replace(x.Text, @"\S+@\S+|\S+\.\S+", "…");
                var kind = x.Level + ": " + gist[..Math.Min(60, gist.Length)];
                if (!kinds.TryGetValue(kind, out var list)) kinds[kind] = list = new();
                var au = MailCheck.ReadAuth(m);
                var dm = au.Clauses.FirstOrDefault(c => c.Method == "dmarc")?.Raw;
                list.Add($"   {r.Date:yyyy-MM-dd} [{f.Name}] {r.FromName} <{r.FromAddress}> {r.Subject}\n      {x.Text}" +
                         (rest.Contains("-v") ? $"\n      by {au.CheckedBy}: {dm}" : ""));
            }
        }
        Console.WriteLine($"{total:N0} received messages, {flagged:N0} flagged, {noAuth:N0} without server checks. Known domains: {known.Count:N0}\n");
        foreach (var (kind, list) in kinds.OrderByDescending(k => k.Value.Count))
        {
            Console.WriteLine($"{list.Count,6}  {kind}");
            foreach (var e in list.TakeLast(perKind)) Console.WriteLine(e);
        }
        break;
    }

    case "link-scan":
    {
        // link-scan [examples] : links whose text shows one site but go to another, split by trusted vs other senders
        var known = index.KnownSenderDomains();
        var seen = new HashSet<long>();
        int total = 0, withMismatch = 0, trustedMismatch = 0;
        var examples = new List<string>();
        var realHosts = new Dictionary<string, int>();
        foreach (var f in index.GetFolders().Where(f => f.Role is not (FolderRoles.Sent or FolderRoles.Drafts or FolderRoles.All or FolderRoles.Important)))
        foreach (var r in index.ListFolder(f.Id))
        {
            if (!seen.Add(r.Id)) continue;
            MimeKit.MimeMessage m;
            try { m = MessageParser.Load(blobs.Read(r.Blob)); } catch { continue; }
            total++;
            string? html = null;
            try { html = m.HtmlBody; } catch { }
            var all = Saddlebag.Core.Security.LinkCheck.FindMismatches(html);
            var mm = Saddlebag.Core.Security.LinkCheck.Suspicious(all, r.FromAddress).ToDictionary(x => x.Href);
            if (mm.Count == 0) continue;
            withMismatch++;
            var au = MailCheck.ReadAuth(m);
            var dom = MailCheck.DomainOf(r.FromAddress);
            var trusted = au.Dmarc == "pass" && known.Contains(dom);
            if (trusted) trustedMismatch++;
            foreach (var x in mm.Values) { var k = MailCheck.OrgOf(x.RealHost); realHosts[k] = realHosts.GetValueOrDefault(k) + 1; }
            var first = mm.Values.First();
            if (!trusted || rest.Contains("-all")) examples.Add($"  {r.Date:yyyy-MM-dd} {(trusted ? "T" : "-")} {r.FromAddress,-38} shows {first.ShownHost} -> {first.RealHost}");
        }
        Console.WriteLine($"{total:N0} messages; {withMismatch:N0} with a mismatched link ({trustedMismatch:N0} from authenticated known senders).");
        Console.WriteLine("Top real destinations: " + string.Join(", ", realHosts.OrderByDescending(x => x.Value).Take(15).Select(x => $"{x.Key} {x.Value}")));
        foreach (var e in examples.TakeLast(rest.Length > 0 ? int.Parse(rest[0]) : 25)) Console.WriteLine(e);
        break;
    }

    case "unsub-scan":
    {
        // unsub-scan : how received mail offers unsubscribing (one-click / mail / web page only), newest per sender
        var seen = new HashSet<long>();
        var bySender = new Dictionary<string, (DateTimeOffset Date, Saddlebag.Core.Security.UnsubscribeInfo Info)>(StringComparer.OrdinalIgnoreCase);
        int total = 0, withHeader = 0;
        foreach (var f in index.GetFolders().Where(f => f.Role is FolderRoles.Inbox or null))
        foreach (var r in index.ListFolder(f.Id))
        {
            if (!seen.Add(r.Id)) continue;
            MimeKit.MimeMessage m;
            try { m = MessageParser.Load(blobs.Read(r.Blob)); } catch { continue; }
            total++;
            if (Saddlebag.Core.Security.Unsubscribe.Parse(m) is not { } info) continue;
            withHeader++;
            var key = r.FromAddress ?? "";
            if (!bySender.TryGetValue(key, out var old) || old.Date < r.Date) bySender[key] = (r.Date, info);
        }
        var senders = bySender.Values.ToList();
        Console.WriteLine($"{total:N0} messages, {withHeader:N0} with List-Unsubscribe, from {senders.Count:N0} senders.");
        Console.WriteLine($"  one-click {senders.Count(s => s.Info.OneClick)}, mail {senders.Count(s => !s.Info.OneClick && s.Info.MailTo != null)}, web page only {senders.Count(s => !s.Info.Automatic)}");
        foreach (var (addr, (date, info)) in bySender.OrderByDescending(x => x.Value.Date).Take(rest.Length > 0 ? int.Parse(rest[0]) : 15))
            Console.WriteLine($"  {date:yyyy-MM-dd} {addr,-45} {(info.OneClick ? "one-click" : info.MailTo != null ? "mail" : "web")}  {info.Web?.Host}");
        break;
    }

    case "folders":
        foreach (var f in index.GetFolders().OrderBy(f => f.AccountId).ThenBy(f => FolderRoles.Rank(f.Role)).ThenBy(f => f.Path))
        {
            var acct = accounts.Get(f.AccountId)?.Name ?? "?";
            var count = index.ListFolder(f.Id).Count;
            Console.WriteLine($"{acct,-12} {f.Path,-40} {f.Role,-8} {count,6} msgs{(f.Selectable ? "" : "  (container)")}");
        }
        break;

    case "ics-scan":
    {
        // ics-scan : messages carrying calendar data (text/calendar or .ics), by METHOD
        var seen = new HashSet<long>();
        var methods = new Dictionary<string, int>();
        var examples = new List<string>();
        foreach (var f in index.GetFolders().Where(f => f.Role is not (FolderRoles.All or FolderRoles.Important)))
        foreach (var r in index.ListFolder(f.Id))
        {
            if (!seen.Add(r.Id)) continue;
            MimeKit.MimeMessage m;
            try { m = MessageParser.Load(blobs.Read(r.Blob)); } catch { continue; }
            var part = m.BodyParts.OfType<MimeKit.MimePart>().FirstOrDefault(p => p.ContentType.IsMimeType("text", "calendar") || (p.FileName ?? "").EndsWith(".ics", StringComparison.OrdinalIgnoreCase));
            if (part is null) continue;
            using var ms = new MemoryStream();
            part.Content?.DecodeTo(ms);
            var text = System.Text.Encoding.UTF8.GetString(ms.ToArray());
            var method = System.Text.RegularExpressions.Regex.Match(text, @"^METHOD:(\S+)", System.Text.RegularExpressions.RegexOptions.Multiline).Groups[1].Value;
            method = method.Length > 0 ? method : "(none)";
            methods[method] = methods.GetValueOrDefault(method) + 1;
            var inv = Saddlebag.Core.Calendar.Invite.From(m);
            examples.Add($"  {r.Date:yyyy-MM-dd} #{r.LocationId} {method,-8} [{r.FolderName}] {r.FromAddress} | {r.Subject}\n      -> {inv?.Method} \"{inv?.Summary}\" {inv?.WhenText} @ {inv?.Location} org={inv?.OrganizerEmail} att={string.Join(",", inv?.Attendees.Select(a => a.Email + "/" + a.Status) ?? [])}");
            if (rest.Contains("-reply") && inv?.Method == "REQUEST") { var rep = inv.BuildReply(new MimeKit.MailboxAddress("Test Person", "me@example.com"), "ACCEPTED"); Console.WriteLine(rep.ToString()); }
        }
        Console.WriteLine(string.Join(", ", methods.Select(x => $"{x.Key} {x.Value}")));
        foreach (var e in examples.OrderByDescending(x => x).Take(rest.Length > 0 ? int.Parse(rest[0]) : 20)) Console.WriteLine(e);
        break;
    }

    case "snooze":
    {
        // snooze <location id> <minutes> : snoozes one message (same as the app's Snooze menu)
        var row = index.GetRowByLocation(long.Parse(rest[0])) ?? throw new ArgumentException("No such location");
        var svc = new Saddlebag.Core.Sync.SnoozeService(index, actions, accounts);
        await svc.SnoozeAsync([row], DateTime.Now.AddMinutes(double.Parse(rest[1])));
        Console.WriteLine($"Snoozed '{row.Subject}' from [{row.FolderName}]; now in: " +
                          string.Join(", ", index.GetLocations(row.Id).Select(l => $"[{l.FolderName}] seen={l.Flags.HasFlag(MailFlags.Seen)}")));
        break;
    }

    case "snooze-wake":
    {
        // snooze-wake : brings back whatever is due
        var svc = new Saddlebag.Core.Sync.SnoozeService(index, actions, accounts) { Error = (w, e) => Console.WriteLine($"{w}: {e.Message}") };
        foreach (var e in await svc.WakeAsync())
            Console.WriteLine($"Woke '{e.Subject}'; now in: " +
                              string.Join(", ", index.GetLocations(e.MessageId).Select(l => $"[{l.FolderName}] seen={l.Flags.HasFlag(MailFlags.Seen)}")));
        Console.WriteLine($"{svc.Entries.Count} still snoozed");
        break;
    }

    case "delete-draft":
    {
        // delete-draft "<exact subject>" : removes drafts with exactly this subject (on the server too)
        var subject = string.Join(' ', rest);
        var drafts = index.Search(subject).Where(r => r.FolderRole == FolderRoles.Drafts && r.Subject == subject).ToList();
        foreach (var d in drafts)
        {
            await actions.DeleteDraftAsync(d);
            Console.WriteLine($"Deleted draft {d.Date:yyyy-MM-dd HH:mm} {d.Subject}");
        }
        if (drafts.Count == 0) Console.WriteLine("No draft with exactly that subject.");
        break;
    }

    case "search":
    {
        var text = string.Join(' ', rest);
        Console.WriteLine($"FTS: {MailQuery.Parse(text).Fts}");
        var found = index.Search(text);
        foreach (var r in found.Take(12))
            Console.WriteLine($"{r.Date:yyyy-MM-dd HH:mm} #{r.LocationId} [{r.FolderName}] {(r.Flags.HasFlag(MailFlags.Seen) ? " " : "U")}{(r.Flags.HasFlag(MailFlags.Flagged) ? "F" : " ")}{(r.HasAttachments ? "A" : " ")} {r.FromAddress,-30} {r.Subject}");
        Console.WriteLine($"{found.Count} found");
        break;
    }

    case "outbox-test":
    {
        // outbox-test : send-later queue round trip. Only in a throwaway data folder (SADDLEBAG_DATA), where nothing can really send.
        if (Environment.GetEnvironmentVariable("SADDLEBAG_DATA") is null) { Console.WriteLine("Set SADDLEBAG_DATA to a throwaway copy first."); break; }
        var outbox = new Saddlebag.Core.Sync.OutboxService(actions, accounts, index) { Error = (w, e) => Console.WriteLine($"  logged: {w}: {e.Message}") };
        var acct = accounts.All.First();
        var msg = new MimeKit.MimeMessage();
        msg.From.Add(new MimeKit.MailboxAddress(acct.FullName, acct.Email));
        msg.To.Add(new MimeKit.MailboxAddress("Test", "test@example.invalid"));
        msg.Subject = "Outbox test";
        msg.Body = new MimeKit.TextPart("plain") { Text = "Hello" };
        var e1 = outbox.Schedule(acct, msg, DateTime.Now.AddMinutes(-1), null);
        var e2 = outbox.Schedule(acct, msg, DateTime.Now.AddHours(2), null);
        Console.WriteLine($"Queued {outbox.Entries.Count}; file reads back: '{outbox.LoadMessage(e1).Subject}' to {e1.To}");
        var sent = await outbox.SendDueAsync();
        Console.WriteLine($"Due run sent {sent.Count}; e1 error='{e1.LastError}' attempts={e1.Attempts} retry={e1.RetryAt:HH:mm}; e2 untouched={e2.Attempts == 0}");
        var again = await outbox.SendDueAsync();
        Console.WriteLine($"Immediate second run sent {again.Count}, attempts still {e1.Attempts} (waits for retry time)");
        outbox.Reschedule(e1, DateTime.Now.AddDays(1));
        Console.WriteLine($"Rescheduled: error cleared={e1.LastError is null}, at {e1.SendAt:ddd HH:mm}");
        var reloaded = new Saddlebag.Core.Sync.OutboxService(actions, accounts, index);
        Console.WriteLine($"Fresh load sees {reloaded.Entries.Count} entries");
        outbox.Remove(e1); outbox.Remove(e2);
        Console.WriteLine($"After removing: {outbox.Entries.Count} left, .eml files left: {Directory.GetFiles(Path.Combine(AppPaths.DataRoot, "outbox"), "*.eml").Length}");
        break;
    }

    case "server-test":
    {
        // server-test <imapPort> <smtpPort> : real sends, moves, undo and outages against a throwaway mail server on this PC
        // (e.g. GreenMail with user test:test). Only in an empty data folder (SADDLEBAG_DATA), so no real account is there.
        if (Environment.GetEnvironmentVariable("SADDLEBAG_DATA") is null || accounts.All.Count > 0) { Console.WriteLine("Set SADDLEBAG_DATA to an empty folder first."); break; }
        int imapPort = int.Parse(rest[0]), smtpPort = int.Parse(rest[1]), bad = 0;
        const int deadPort = 9; // nothing answers here: "the server is away"
        void Check(string what, bool ok) { Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {what}"); if (!ok) bad++; }
        var problems = new List<string>();
        actions.Problem = (w, e) => problems.Add(w);
        var a = new AccountConfig
        {
            Name = "Local", Email = "test@localhost", FullName = "Test",
            Imap = new ServerConfig { Host = "127.0.0.1", Port = imapPort, Security = TransportSecurity.None, UserName = "test" },
            Smtp = new ServerConfig { Host = "127.0.0.1", Port = smtpPort, Security = TransportSecurity.None, UserName = "test" },
        };
        creds.Set(CredentialStore.ImapKey(a.Id), "test");
        accounts.Save(a);
        index.OwnAddresses = () => accounts.All.SelectMany(x => x.AllAddresses);
        void Imap(bool up) { a.Imap!.Port = up ? imapPort : deadPort; accounts.Save(a); }
        async Task Sync() { var x = accounts.Get(a.Id)!; await actions.FlushPendingAsync(x.Id); await new ImapSyncer(x, creds, blobs, index).SyncAsync(null, default); }
        MimeKit.MimeMessage Mail(string subject)
        {
            var m = new MimeKit.MimeMessage { Subject = subject, Body = new MimeKit.TextPart("plain") { Text = "Hello " + subject } };
            m.From.Add(new MimeKit.MailboxAddress("Test", a.Email)); m.To.Add(new MimeKit.MailboxAddress("Test", a.Email));
            return m;
        }
        // What the server itself says, through a connection of our own.
        async Task<List<(string Subject, bool Seen)>> OnServer(string folder)
        {
            var live = a.Imap!.Port; a.Imap.Port = imapPort;
            using var c = await ImapConnector.ConnectImapAsync(a, creds, default);
            a.Imap.Port = live;
            var fo = await c.GetFolderAsync(folder); await fo.OpenAsync(MailKit.FolderAccess.ReadOnly);
            var ids = await fo.SearchAsync(MailKit.Search.SearchQuery.All);
            if (ids.Count == 0) return [];
            var l = await fo.FetchAsync(ids, new MailKit.FetchRequest(MailKit.MessageSummaryItems.Envelope | MailKit.MessageSummaryItems.Flags));
            return l.Select(s => (s.Envelope?.Subject ?? "", s.Flags!.Value.HasFlag(MailKit.MessageFlags.Seen))).ToList();
        }
        List<MessageRow> Here(string path) => index.ListFolder(index.FindFolder(a.Id, path)!.Id);

        await Sync();
        foreach (var n in new[] { "Sent", "Trash", "Archive" }) await actions.CreateFolderAsync(a, null, n);
        await Sync();

        Console.WriteLine("Sending");
        await actions.SendAsync(a, Mail("one")); await actions.SendAsync(a, Mail("two")); await actions.SendAsync(a, Mail("three"));
        await Sync();
        Check("three mails arrived, three copies in Sent", (await OnServer("INBOX")).Count == 3 && (await OnServer("Sent")).Count == 3);

        Console.WriteLine("Sent, but the Sent folder can't be reached");
        var outbox = new OutboxService(actions, accounts, index) { Error = (w, e) => problems.Add(w) };
        Imap(false);
        outbox.Schedule(a, Mail("later"), DateTime.Now.AddMinutes(-1), null);
        var went = await outbox.SendDueAsync();
        Check("send later counts it as sent and takes it off the list", went.Count == 1 && outbox.Entries.Count == 0);
        await outbox.SendDueAsync(outbox.Entries.Select(x => x.Id).ToList());
        Check("it went out once", (await OnServer("INBOX")).Count(x => x.Subject == "later") == 1);
        Check("you're told the copy is waiting", problems.Any(p => p.StartsWith("Your message was sent.")));
        Imap(true);
        await Sync();
        Check("the copy is filed at the next sync", (await OnServer("Sent")).Count(x => x.Subject == "later") == 1);
        await Sync();
        Check("and only once", (await OnServer("Sent")).Count(x => x.Subject == "later") == 1 && Here("Sent").Count(r => r.Subject == "later") == 1);

        Console.WriteLine("The outgoing server is away");
        a.Smtp!.Port = deadPort; accounts.Save(a);
        outbox.Schedule(a, Mail("retry"), DateTime.Now.AddMinutes(-1), null);
        Check("not sent: stays on the list with a retry", (await outbox.SendDueAsync()).Count == 0 && outbox.Entries is [{ Attempts: 1 }]);
        a.Smtp.Port = smtpPort; accounts.Save(a);
        Check("goes when it's back", (await outbox.SendDueAsync([outbox.Entries[0].Id])).Count == 1 && (await OnServer("INBOX")).Count(x => x.Subject == "retry") == 1);

        Console.WriteLine("Marking read while the server is away");
        await Sync();
        Imap(false);
        var two = Here("INBOX").First(r => r.Subject == "two");
        await actions.SetFlagsAsync([two], MailFlags.Seen, true);
        Check("shown as read here, still unread there", Here("INBOX").First(r => r.Subject == "two").Flags.HasFlag(MailFlags.Seen) && !(await OnServer("INBOX")).First(x => x.Subject == "two").Seen);
        Imap(true);
        // A sync that skips the queue must not undo it.
        await new ImapSyncer(accounts.Get(a.Id)!, creds, blobs, index).SyncAsync(null, default);
        Check("a sync doesn't put it back to unread", Here("INBOX").First(r => r.Subject == "two").Flags.HasFlag(MailFlags.Seen));
        await Sync();
        Check("sent to the server when it's back, queue empty", (await OnServer("INBOX")).First(x => x.Subject == "two").Seen && index.PendingFlags(a.Id).Count == 0);

        Console.WriteLine("Undo");
        FolderInfo F(string p) => index.FindFolder(a.Id, p)!;
        var picked = Here("INBOX").Where(r => r.Subject is "one" or "two").ToList();
        var deleted = await actions.DeleteAsync(picked);
        Check("two deleted to Trash", deleted.Count == 2 && (await OnServer("Trash")).Count == 2 && Here("INBOX").All(r => r.Subject is not ("one" or "two")));
        await Sync(); // a sync in between must not matter
        Check("undo puts both back", await actions.PutBackAsync(deleted) == 2);
        var inbox = await OnServer("INBOX");
        Check("on the server too, read marks kept", inbox.Count(x => x.Subject is "one" or "two") == 2 && inbox.First(x => x.Subject == "two").Seen && !inbox.First(x => x.Subject == "one").Seen && (await OnServer("Trash")).Count == 0);
        var archived = await actions.MoveAsync(Here("INBOX").Where(r => r.Subject == "three").ToList(), F("Archive"));
        Check("archive and undo", (await OnServer("Archive")).Count == 1 && await actions.PutBackAsync(archived) == 1 && (await OnServer("Archive")).Count == 0);
        Check("undoing twice does nothing", await actions.PutBackAsync(archived) == 0);

        Console.WriteLine("Deleting for good while the server is away");
        await actions.DeleteAsync(Here("INBOX").Where(r => r.Subject == "one").ToList());
        Imap(false);
        try { await actions.DeleteAsync(Here("Trash")); } catch (Exception) { }
        Check("stays in Trash here until the server has done it", Here("Trash").Count == 1);
        Imap(true);
        var gone = await actions.DeleteAsync(Here("Trash"));
        Check("then goes, with nothing to undo", gone.Count == 0 && Here("Trash").Count == 0 && (await OnServer("Trash")).Count == 0);

        Console.WriteLine("People you know");
        index.AddWrittenTo(["Someone <Someone@Example.invalid>"]);
        Check("an address you've written to counts, whatever the capitals", index.IsContact("someone@example.INVALID"));
        Check("you yourself don't", !index.IsContact(a.Email));
        Check("a stranger doesn't", !index.IsContact("nobody@example.invalid"));

        Console.WriteLine(bad == 0 ? "ALL PASS" : $"{bad} FAILED");
        foreach (var p in problems.Distinct()) Console.WriteLine($"  reported: {p}");
        break;
    }

    case "stats":
    {
        var (m, l) = index.Stats();
        var size = Directory.Exists(AppPaths.MessagesDir)
            ? new DirectoryInfo(AppPaths.MessagesDir).EnumerateFiles("*.eml", SearchOption.AllDirectories).Sum(f => f.Length) : 0;
        Console.WriteLine($"{m} messages ({size / 1048576.0:N0} MB of .eml), {l} folder entries, {index.ListContacts().Count} contacts");
        break;
    }

    default:
        Console.WriteLine("""
            saddlebag-cli where | tb-analyze [--primary pw] | tb-import [--primary pw] | accounts | test <account>
                          sync [account] [--max N] [--folder PATH] | folders | search <words> | stats
            """);
        break;
}
return 0;
