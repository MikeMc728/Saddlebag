using System.IO;
using System.IO.Compression;
using System.Text;
using Saddlebag.Core;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Import;
using Saddlebag.Core.Storage;

namespace Saddlebag.Services;

/// <summary>
/// A daily zip of what exists only on this PC: accounts (no passwords), settings, rules and contacts. Mail itself is
/// on the servers and isn't in it. Restoring adds the contacts at once and puts the rest back at the next start.
/// </summary>
public static class Backup
{
    /// <summary>For new installs; a network share or synced folder is better (Settings > Backup).</summary>
    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Saddlebag backups");
    public const int Keep = 30;
    private const string Prefix = "saddlebag-";

    private static string PendingDir => Path.Combine(AppPaths.DataRoot, "restore-pending");
    private static string RulesDir => Path.Combine(AppPaths.DataRoot, "rules");

    /// <summary>Each PC gets its own folder under the backup folder.</summary>
    public static string FolderFor(string root) => Path.Combine(root, Environment.MachineName);

    /// <summary>Makes a backup and deletes the oldest beyond <see cref="Keep"/>. Returns the new file.</summary>
    public static string Run(string root)
    {
        var dir = FolderFor(root);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"{Prefix}{DateTime.Now:yyyy-MM-dd-HHmmss}.zip");
        var part = path + ".part";
        var contacts = 0;
        using (var zip = ZipFile.Open(part, ZipArchiveMode.Create))
        {
            if (File.Exists(AppPaths.AccountsFile)) Put(zip, "accounts.json", ReadShared(AppPaths.AccountsFile));
            Put(zip, "settings.json", AppServices.Settings.ToJson());
            if (Directory.Exists(RulesDir))
                foreach (var f in Directory.GetFiles(RulesDir, "*.json"))
                    Put(zip, "rules/" + Path.GetFileName(f), ReadShared(f));
            foreach (var book in AppServices.Index.ContactBooks())
            {
                var list = AppServices.Index.ListContacts(book);
                contacts += list.Count;
                Put(zip, $"contacts/{SafeName(book)}.vcf", VCard.Write(list));
            }
            Put(zip, "README.txt", Readme(contacts));
        }
        File.Move(part, path, true);

        foreach (var old in Directory.GetFiles(dir, Prefix + "*.zip").OrderDescending(StringComparer.Ordinal).Skip(Keep))
            File.Delete(old);
        foreach (var stale in Directory.GetFiles(dir, "*.part").Where(f => f != part && File.GetLastWriteTime(f) < DateTime.Now.AddDays(-1)))
            File.Delete(stale);
        return path;
    }

    private static string Readme(int contacts) => $"""
        Saddlebag backup from {Environment.MachineName}, {DateTime.Now:dddd d MMMM yyyy, HH:mm}
        {AppInfo.Describe()}

        accounts.json   your accounts (server names, user names; NO passwords: enter them again after a restore)
        settings.json   settings, templates, saved searches, trusted senders, the moving-address checklist
        rules\          mail rules, one file per account
        contacts\       {contacts} contacts, one vCard file per address book (opens in any mail or contacts program)

        Mail isn't in here: it stays on your mail servers and comes back with the first sync.

        To restore: Saddlebag > Settings > Backup > Restore..., pick this file. Contacts are added straight away
        (nothing is removed). Settings, accounts and rules are put back when Saddlebag restarts.
        """;

    private static void Put(ZipArchive zip, string name, string text)
    {
        using var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        w.Write(text);
    }

    private static string ReadShared(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    private static string SafeName(string book) =>
        string.Concat(book.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)) is { Length: > 0 } s ? s : "Contacts";

    // ------------------------------------------------------------------ restore

    /// <summary>What a backup holds, compared with this install.</summary>
    public sealed record Contents(string File, DateTime Made, string FromPc, int Contacts, int NewContacts,
        List<string> AccountsAdded, List<string> AccountsKnown, int RuleFiles, bool HasSettings);

    public static Contents Inspect(string file)
    {
        using var zip = ZipFile.OpenRead(file);
        var (contacts, fresh) = (0, 0);
        foreach (var (book, list) in ContactsIn(zip))
        {
            contacts += list.Count;
            fresh += list.Count(IsNew);
        }
        var (added, known) = (new List<string>(), new List<string>());
        foreach (var a in AccountsIn(zip))
            (Match(a) is null ? added : known).Add(a.Email);
        var readme = Text(zip, "README.txt") ?? "";
        var pc = readme.StartsWith("Saddlebag backup from ", StringComparison.Ordinal) ? readme[22..].Split(',')[0] : "?";
        return new Contents(file, File.GetLastWriteTime(file), pc, contacts, fresh, added, known,
            zip.Entries.Count(e => e.FullName.StartsWith("rules/", StringComparison.Ordinal)), zip.GetEntry("settings.json") is not null);
    }

    /// <summary>Adds the contacts that aren't here yet now; settings, accounts and rules wait for the restart.</summary>
    public static int Restore(string file)
    {
        using var zip = ZipFile.OpenRead(file);
        var added = 0;
        foreach (var (_, list) in ContactsIn(zip))
            foreach (var c in list.Where(IsNew))
            {
                c.Id = 0;
                AppServices.Index.SaveContact(c);
                added++;
            }

        if (Directory.Exists(PendingDir)) Directory.Delete(PendingDir, true);
        Directory.CreateDirectory(PendingDir);
        foreach (var e in zip.Entries.Where(e => e.FullName is "settings.json" or "accounts.json" || e.FullName.StartsWith("rules/", StringComparison.Ordinal)))
        {
            var to = Path.Combine(PendingDir, e.FullName.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            e.ExtractToFile(to, true);
        }
        return added;
    }

    /// <summary>
    /// At start, before anything is loaded: puts back what a restore left waiting. Accounts that are already here
    /// (same address) are kept as they are and get the backup's rules; the others are added, without passwords.
    /// </summary>
    public static void ApplyPendingRestore()
    {
        if (!Directory.Exists(PendingDir)) return;
        try
        {
            var settings = Path.Combine(PendingDir, "settings.json");
            if (File.Exists(settings)) File.Copy(settings, AppPaths.SettingsFile, true);

            var idMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var accountsFile = Path.Combine(PendingDir, "accounts.json");
            if (File.Exists(accountsFile))
            {
                var here = new AccountStore();
                foreach (var a in new AccountStore(accountsFile).All)
                {
                    var same = here.All.FirstOrDefault(x => x.Email.Equals(a.Email, StringComparison.OrdinalIgnoreCase));
                    if (same is null) here.Save(a);
                    idMap[a.Id] = same?.Id ?? a.Id;
                }
            }

            var rules = Path.Combine(PendingDir, "rules");
            if (Directory.Exists(rules))
            {
                Directory.CreateDirectory(RulesDir);
                foreach (var f in Directory.GetFiles(rules, "*.json"))
                {
                    var id = Path.GetFileNameWithoutExtension(f);
                    File.Copy(f, Path.Combine(RulesDir, (idMap.TryGetValue(id, out var mapped) ? mapped : id) + ".json"), true);
                }
            }
            Directory.Delete(PendingDir, true);
            Log.Info("Restored settings, accounts and rules from a backup");
        }
        catch (Exception ex)
        {
            Log.Error("Restoring from a backup", ex);
        }
    }

    private static IEnumerable<(string Book, List<Contact> List)> ContactsIn(ZipArchive zip) =>
        zip.Entries.Where(e => e.FullName.StartsWith("contacts/", StringComparison.Ordinal) && e.Name.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase))
            .Select(e => (Path.GetFileNameWithoutExtension(e.Name), VCard.ParseFile(Text(zip, e.FullName)!, Path.GetFileNameWithoutExtension(e.Name))));

    private static IEnumerable<AccountConfig> AccountsIn(ZipArchive zip)
    {
        var text = Text(zip, "accounts.json");
        if (text is null) return [];
        var tmp = Path.Combine(AppPaths.TempDir, $"accounts-{Guid.NewGuid():N}.json");
        try { File.WriteAllText(tmp, text); return new AccountStore(tmp).All; }
        finally { File.Delete(tmp); }
    }

    private static AccountConfig? Match(AccountConfig a) =>
        AppServices.Accounts.All.FirstOrDefault(x => x.Email.Equals(a.Email, StringComparison.OrdinalIgnoreCase));

    /// <summary>Not here yet: none of its addresses is known, or (without addresses) no contact of that name or those phone numbers in that book.</summary>
    private static bool IsNew(Contact c) => c.Emails.Count > 0
        ? c.Emails.All(e => AppServices.Index.FindContactByEmail(e) is null)
        : !AppServices.Index.ListContacts(c.Book).Any(x => x.Emails.Count == 0 &&
              (x.BestName == c.BestName || (c.Phones.Count > 0 && x.Phones.SequenceEqual(c.Phones))));

    private static string? Text(ZipArchive zip, string name)
    {
        if (zip.GetEntry(name) is not { } e) return null;
        using var r = new StreamReader(e.Open());
        return r.ReadToEnd();
    }
}
