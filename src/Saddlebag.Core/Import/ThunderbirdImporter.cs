using Microsoft.Data.Sqlite;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Security;
using Saddlebag.Core.Storage;

namespace Saddlebag.Core.Import;

public sealed record ThunderbirdProfile(string Name, string Path, bool IsDefault);

public sealed class ImportedAccount
{
    public required AccountConfig Account { get; init; }
    public string? ImapPassword { get; set; }
    public string? SmtpPassword { get; set; }
    public List<string> Notes { get; } = new();
    public bool Selected { get; set; } = true;
    public bool Supported { get; init; } = true;
    /// <summary>Thunderbird message filters for this account, converted to Saddlebag rules.</summary>
    public List<Saddlebag.Core.Rules.Rule> Rules { get; } = new();
}

public sealed class ImportedBook
{
    public required string Name { get; init; }
    public bool IsCollected { get; init; }
    public List<Contact> Contacts { get; } = new();
    public List<(string Email, string Name, int Uses)> Collected { get; } = new();
    public bool Selected { get; set; } = true;
    public int Count => IsCollected ? Collected.Count : Contacts.Count;
}

public sealed class ImportPlan
{
    public required ThunderbirdProfile Profile { get; init; }
    public List<ImportedAccount> Accounts { get; } = new();
    public List<ImportedBook> Books { get; } = new();
    public bool NeedsPrimaryPassword { get; set; }
    public string? PasswordError { get; set; }
}

public static class ThunderbirdImporter
{
    public static string ThunderbirdRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Thunderbird");

    public static List<ThunderbirdProfile> FindProfiles()
    {
        var ini = Path.Combine(ThunderbirdRoot, "profiles.ini");
        var result = new List<ThunderbirdProfile>();
        if (!File.Exists(ini)) return result;

        // One [Install...] section per Thunderbird install folder; an old install can leave a stale default behind.
        var installDefaults = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sections = new List<Dictionary<string, string>>();
        Dictionary<string, string>? current = null;
        string? sectionName = null;
        foreach (var raw in File.ReadAllLines(ini))
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                sectionName = line[1..^1];
                current = new(StringComparer.OrdinalIgnoreCase) { ["__section"] = sectionName };
                sections.Add(current);
                continue;
            }
            var eq = line.IndexOf('=');
            if (eq <= 0 || current is null) continue;
            current[line[..eq]] = line[(eq + 1)..];
        }

        foreach (var s in sections)
            if (s["__section"].StartsWith("Install", StringComparison.OrdinalIgnoreCase) && s.TryGetValue("Default", out var d))
                installDefaults.Add(d);

        foreach (var s in sections.Where(s => s["__section"].StartsWith("Profile", StringComparison.OrdinalIgnoreCase)))
        {
            if (!s.TryGetValue("Path", out var p)) continue;
            var relative = !s.TryGetValue("IsRelative", out var rel) || rel == "1";
            var full = relative ? Path.Combine(ThunderbirdRoot, p.Replace('/', '\\')) : p;
            if (!File.Exists(Path.Combine(full, "prefs.js"))) continue;
            var isDefault = installDefaults.Count > 0
                ? installDefaults.Contains(p)
                : s.TryGetValue("Default", out var def) && def == "1";
            result.Add(new(s.GetValueOrDefault("Name") ?? p, full, isDefault));
        }

        // The one actually used comes first (of several install defaults, the one used last); skip empty leftovers.
        return result
            .OrderByDescending(r => r.IsDefault)
            .ThenByDescending(r => File.GetLastWriteTime(Path.Combine(r.Path, "prefs.js")))
            .ToList();
    }

    public static ImportPlan Analyze(ThunderbirdProfile profile, string primaryPassword = "")
    {
        var plan = new ImportPlan { Profile = profile };
        var prefs = ThunderbirdPrefs.Load(Path.Combine(profile.Path, "prefs.js"));

        List<NssPasswordDecryptor.Login> logins = new();
        try
        {
            logins = NssPasswordDecryptor.Open(profile.Path, primaryPassword).ReadLogins(profile.Path);
        }
        catch (PrimaryPasswordRequiredException)
        {
            plan.NeedsPrimaryPassword = true;
        }
        catch (Exception ex)
        {
            plan.PasswordError = ex.Message;
        }

        ReadAccounts(prefs, logins, plan);
        ReadAddressBooks(prefs, profile.Path, plan);
        return plan;
    }

    private static void ReadAccounts(ThunderbirdPrefs prefs, List<NssPasswordDecryptor.Login> logins, ImportPlan plan)
    {
        var accountIds = (prefs.String("mail.accountmanager.accounts") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var acc in accountIds)
        {
            var server = prefs.String($"mail.account.{acc}.server");
            if (server is null) continue;
            var sp = $"mail.server.{server}.";
            var type = prefs.String(sp + "type") ?? "";
            if (type is "none" or "rss" or "nntp" or "movemail") continue;

            var identityId = (prefs.String($"mail.account.{acc}.identities") ?? "").Split(',')[0].Trim();
            var ip = $"mail.identity.{identityId}.";
            var email = prefs.String(ip + "useremail") ?? prefs.String(sp + "userName") ?? "";
            var host = prefs.String(sp + "hostname") ?? "";
            var user = prefs.String(sp + "userName") ?? email;
            var socket = prefs.Int(sp + "socketType");
            var imapSecurity = ToSecurity(socket);
            var port = (int)(prefs.Int(sp + "port") ?? (socket == 3 ? 993 : 143));

            var account = new AccountConfig
            {
                Name = PrettyName(prefs.String(sp + "name"), email, host),
                Email = email,
                FullName = prefs.String(ip + "fullName") ?? "",
                Imap = new ServerConfig { Host = host, Port = port, Security = imapSecurity, UserName = user },
            };

            var imported = new ImportedAccount { Account = account, Supported = type == "imap" };
            imported.Rules.AddRange(ThunderbirdFilters.Load(ThunderbirdFilters.FileFor(plan.Profile.Path, host)));
            if (type != "imap")
                imported.Notes.Add($"This is a {type.ToUpperInvariant()} account. Saddlebag only does IMAP, so check if the server offers IMAP.");

            // Signature
            var sig = prefs.String(ip + "htmlSigText");
            if (!string.IsNullOrWhiteSpace(sig))
                account.Signature = prefs.Bool(ip + "htmlSigFormat") == true ? sig : System.Net.WebUtility.HtmlEncode(sig).Replace("\n", "<br>");

            // SMTP
            var smtpId = prefs.String(ip + "smtpServer") ?? prefs.String("mail.smtp.defaultserver");
            if (smtpId is not null)
            {
                var smp = $"mail.smtpserver.{smtpId}.";
                var trySsl = prefs.Int(smp + "try_ssl");
                var smtpPort = (int)(prefs.Int(smp + "port") ?? 0);
                if (smtpPort == 0) smtpPort = trySsl == 3 ? 465 : 587;
                account.Smtp = new ServerConfig
                {
                    Host = prefs.String(smp + "hostname") ?? "",
                    Port = smtpPort,
                    Security = ToSecurity(trySsl),
                    UserName = prefs.String(smp + "username") ?? user,
                };
                if (prefs.Int(smp + "authMethod") == 10 && account.IsGmail)
                    account.Smtp.UserName = email;
            }

            // Passwords
            imported.ImapPassword = logins.FirstOrDefault(l => SameHost(l.Hostname, "imap", host) && SameUser(l.UserName, user))?.Password
                                    ?? logins.FirstOrDefault(l => SameHost(l.Hostname, "imap", host))?.Password;
            if (account.Smtp is not null)
                imported.SmtpPassword = logins.FirstOrDefault(l => SameHost(l.Hostname, "smtp", account.Smtp.Host) && SameUser(l.UserName, account.Smtp.UserName))?.Password
                                        ?? logins.FirstOrDefault(l => SameHost(l.Hostname, "smtp", account.Smtp.Host))?.Password;

            var oauth = prefs.Int(sp + "authMethod") == 10;
            if (account.IsGmail)
            {
                imported.ImapPassword = null;
                imported.SmtpPassword = null;
                imported.Notes.Add("Thunderbird signs in to Gmail with Google's OAuth, which Saddlebag can't reuse. "
                                   + "Create an app password (myaccount.google.com/apppasswords) and enter it here.");
            }
            else if (oauth && IsMicrosoftHost(host))
            {
                // Outlook.com / Microsoft 365: Saddlebag signs in with Microsoft itself (Thunderbird's tokens can't be reused).
                imported.ImapPassword = null;
                imported.SmtpPassword = null;
                account.Auth = AuthMethod.Microsoft;
                if (account.Smtp is not null) account.Smtp.UserName = account.Imap!.UserName;
                imported.Notes.Add("Signs in with Microsoft: select the account in Accounts and press \"Sign in with Microsoft\".");
            }
            else if (oauth)
            {
                // A saved imap:// password next to OAuth is a leftover from before; the server won't take it.
                imported.ImapPassword = null;
                imported.SmtpPassword = null;
                imported.Notes.Add("Thunderbird uses OAuth for this account. Enter a password or app password.");
            }
            else if (imported.ImapPassword is null)
            {
                imported.Notes.Add(plan.NeedsPrimaryPassword
                    ? "The password is locked by Thunderbird's primary password."
                    : "Thunderbird had no saved password for this account.");
            }

            plan.Accounts.Add(imported);
        }
    }

    /// <summary>Exchange Online / Outlook.com IMAP servers (the ones Microsoft sign-in works with).</summary>
    public static bool IsMicrosoftHost(string host) =>
        host.Equals("outlook.office365.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".outlook.com", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("outlook.com", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".office365.com", StringComparison.OrdinalIgnoreCase);

    private static string PrettyName(string? tbName, string email, string host)
    {
        if (host.Contains("gmail", StringComparison.OrdinalIgnoreCase)) return "Gmail";
        if (!string.IsNullOrWhiteSpace(tbName) && tbName != email) return tbName;
        var at = email.IndexOf('@');
        if (at > 0)
        {
            var domain = email[(at + 1)..];
            var dot = domain.IndexOf('.');
            return dot > 0 ? domain[..dot] : domain;
        }
        return host;
    }

    private static TransportSecurity ToSecurity(long? socketType) => socketType switch
    {
        0 or 1 => TransportSecurity.None,
        2 => TransportSecurity.StartTls,
        3 => TransportSecurity.SslOnConnect,
        _ => TransportSecurity.Auto,
    };

    private static bool SameHost(string loginHost, string scheme, string host) =>
        string.Equals(loginHost, $"{scheme}://{host}", StringComparison.OrdinalIgnoreCase);

    private static bool SameUser(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------- address books

    private static void ReadAddressBooks(ThunderbirdPrefs prefs, string profileDir, ImportPlan plan)
    {
        var books = new Dictionary<string, (string File, string Name)>(StringComparer.OrdinalIgnoreCase)
        {
            ["pab"] = ("abook.sqlite", "Personal Address Book"),
            ["history"] = ("history.sqlite", "Collected Addresses"),
        };
        foreach (var name in prefs.Names("ldap_2.servers.").Where(n => n.EndsWith(".filename")))
        {
            var key = name["ldap_2.servers.".Length..^".filename".Length];
            var file = prefs.String(name);
            if (string.IsNullOrEmpty(file) || !file.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase)) continue;
            var desc = prefs.String($"ldap_2.servers.{key}.description");
            books[key] = (file, string.IsNullOrWhiteSpace(desc) ? books.GetValueOrDefault(key).Name ?? key : desc);
        }

        foreach (var (key, (file, bookName)) in books)
        {
            var path = Path.Combine(profileDir, file);
            if (!File.Exists(path)) continue;
            var cards = ReadCards(path);
            var isHistory = key.Equals("history", StringComparison.OrdinalIgnoreCase);
            var book = new ImportedBook { Name = bookName, IsCollected = isHistory };

            foreach (var (uid, props) in cards)
            {
                var contact = ToContact(uid, props, bookName);
                if (isHistory)
                {
                    var uses = int.TryParse(props.GetValueOrDefault("PopularityIndex"), out var p) ? Math.Max(1, p) : 1;
                    foreach (var e in contact.Emails) book.Collected.Add((e, contact.BestName == e ? "" : contact.BestName, uses));
                }
                else if (contact.Emails.Count > 0 || !string.IsNullOrWhiteSpace(contact.DisplayName) || contact.Phones.Count > 0)
                {
                    book.Contacts.Add(contact);
                }
            }
            if (book.Count > 0) plan.Books.Add(book);
        }
    }

    private static Dictionary<string, Dictionary<string, string>> ReadCards(string sqlitePath)
    {
        var tmpDir = Path.Combine(AppPaths.TempDir, "tb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        var cards = new Dictionary<string, Dictionary<string, string>>();
        try
        {
            var copy = Path.Combine(tmpDir, Path.GetFileName(sqlitePath));
            File.Copy(sqlitePath, copy);
            if (File.Exists(sqlitePath + "-wal")) File.Copy(sqlitePath + "-wal", copy + "-wal");

            using var c = new SqliteConnection($"Data Source={copy};Pooling=False");
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT card, name, value FROM properties";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var card = r.GetString(0);
                if (!cards.TryGetValue(card, out var props)) cards[card] = props = new(StringComparer.OrdinalIgnoreCase);
                props[r.GetString(1)] = r.IsDBNull(2) ? "" : Convert.ToString(r.GetValue(2)) ?? "";
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tmpDir, true); } catch (IOException) { }
        }
        return cards;
    }

    private static Contact ToContact(string uid, Dictionary<string, string> p, string book)
    {
        var c = new Contact { Book = book, SourceUid = uid };
        if (p.TryGetValue("_vCard", out var vcard) && !string.IsNullOrWhiteSpace(vcard))
            VCard.Fill(c, vcard);

        string Get(string k) => p.GetValueOrDefault(k)?.Trim() ?? "";
        if (c.DisplayName.Length == 0) c.DisplayName = Get("DisplayName");
        if (c.FirstName.Length == 0) c.FirstName = Get("FirstName");
        if (c.LastName.Length == 0) c.LastName = Get("LastName");
        if (c.Nickname.Length == 0) c.Nickname = Get("NickName");
        if (c.Organization.Length == 0) c.Organization = Get("Company");
        if (c.Notes.Length == 0) c.Notes = Get("Notes");
        foreach (var e in new[] { Get("PrimaryEmail"), Get("SecondEmail") })
            if (e.Length > 0 && !c.Emails.Contains(e, StringComparer.OrdinalIgnoreCase)) c.Emails.Add(e);
        foreach (var (k, label) in new[] { ("CellularNumber", "Mobile"), ("HomePhone", "Home"), ("WorkPhone", "Work"), ("FaxNumber", "Fax") })
        {
            var v = Get(k);
            if (v.Length > 0 && !c.Phones.Any(x => x.EndsWith(v))) c.Phones.Add($"{label}: {v}");
        }
        return c;
    }

    // ------------------------------------------------------------------ apply

    public sealed record ApplyResult(int Accounts, int Contacts, int Collected, int Rules = 0, List<string>? AlreadyThere = null);

    /// <summary>Adds imported rules to an account (skipping ones with the same name). Returns how many were added.</summary>
    public static int AddRules(string accountId, IEnumerable<Saddlebag.Core.Rules.Rule> rules)
    {
        var set = Saddlebag.Core.Rules.RuleSet.Load(accountId);
        var added = 0;
        foreach (var r in rules)
        {
            if (set.Rules.Any(x => x.Name.Equals(r.Name, StringComparison.OrdinalIgnoreCase))) continue;
            set.Rules.Add(r);
            added++;
        }
        if (added > 0) set.Save(accountId);
        return added;
    }

    public static ApplyResult Apply(ImportPlan plan, AccountStore accounts, CredentialStore creds, MailIndex index)
    {
        int nAccounts = 0, nContacts = 0, nCollected = 0, nRules = 0;
        var alreadyThere = new List<string>();
        foreach (var a in plan.Accounts.Where(a => a.Selected && a.Supported))
        {
            // Same address already set up against another host name (e.g. Thunderbird uses the server's LAN IP):
            // it's the same mailbox, so leave the working account alone rather than add a second copy.
            if (accounts.All.Any(x => string.Equals(x.Email, a.Account.Email, StringComparison.OrdinalIgnoreCase)
                                      && !string.Equals(x.Imap?.Host, a.Account.Imap?.Host, StringComparison.OrdinalIgnoreCase)))
            {
                alreadyThere.Add(a.Account.Email);
                continue;
            }
            var existing = accounts.All.FirstOrDefault(x =>
                string.Equals(x.Email, a.Account.Email, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.Imap?.Host, a.Account.Imap?.Host, StringComparison.OrdinalIgnoreCase));
            var target = a.Account;
            // Two accounts on one domain would both be called after the domain: use the mailbox name instead.
            if (existing is null && accounts.All.Any(x => string.Equals(x.Name, target.Name, StringComparison.OrdinalIgnoreCase)))
            {
                var at = target.Email.IndexOf('@');
                target.Name = at > 0 ? target.Email[..at] : target.Email;
            }
            if (existing is not null)
            {
                target = existing;
                target.Imap = a.Account.Imap;
                target.Smtp = a.Account.Smtp;
                if (a.Account.UsesMicrosoftSignIn) target.Auth = AuthMethod.Microsoft;
                if (string.IsNullOrWhiteSpace(target.FullName)) target.FullName = a.Account.FullName;
                if (string.IsNullOrWhiteSpace(target.Signature)) target.Signature = a.Account.Signature;
            }
            accounts.Save(target);
            if (!string.IsNullOrEmpty(a.ImapPassword)) creds.Set(CredentialStore.ImapKey(target.Id), a.ImapPassword);
            nRules += AddRules(target.Id, a.Rules);
            if (!string.IsNullOrEmpty(a.SmtpPassword) && a.SmtpPassword != a.ImapPassword)
                creds.Set(CredentialStore.SmtpKey(target.Id), a.SmtpPassword);
            nAccounts++;
        }

        foreach (var b in plan.Books.Where(b => b.Selected))
        {
            foreach (var c in b.Contacts) { index.SaveContact(c); nContacts++; }
            foreach (var (email, name, uses) in b.Collected) { index.CollectAddress(email, name, uses); nCollected++; }
        }
        return new(nAccounts, nContacts, nCollected, nRules, alreadyThere);
    }
}
