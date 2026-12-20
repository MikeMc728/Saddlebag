using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Saddlebag.Core.Storage;

/// <summary>
/// What you type in the search box: plain words (found anywhere, as word starts), "exact phrases", -excluded
/// words, and filters such as from:anna is:unread has:attachment newer:30d in:sent. Saved searches are these too.
/// </summary>
public sealed partial class MailQuery
{
    public const string Help = """
        Words match the start of words anywhere in the message. "Quotes" for an exact phrase, -word to leave one out.
        from:anna   to:bob   subject:invoice   from:contacts (people you know: your contacts and anyone you have written to)
        is:unread   is:read   is:flagged   is:unflagged   is:answered   has:attachment
        newer:7d   older:1y   (d, w, m, y)   after:2026-11-01   before:2026-12-01
        in:inbox   in:sent   in:drafts   in:archive   in:junk   in:trash   in:snoozed   in:"folder name"   in:anywhere
        Junk, Trash and Snoozed are left out unless you ask for them with in:
        """;

    /// <summary>The full-text part (SQLite FTS5 syntax), empty if there are no words.</summary>
    public string Fts { get; private set; } = "";
    public bool? Unread { get; private set; }
    public bool? Flagged { get; private set; }
    public bool Answered { get; private set; }
    public bool HasAttachment { get; private set; }
    public bool FromContacts { get; private set; }
    public DateTimeOffset? After { get; private set; }
    public DateTimeOffset? Before { get; private set; }
    /// <summary>Folder roles (FolderRoles.*) to look in; empty = the usual places.</summary>
    public List<string> Roles { get; } = new();
    /// <summary>Folders named this (any account).</summary>
    public List<string> FolderNames { get; } = new();
    public bool Anywhere { get; private set; }

    public bool IsEmpty => Fts.Length == 0 && Unread is null && Flagged is null && !Answered && !HasAttachment && !FromContacts
                           && After is null && Before is null && Roles.Count == 0 && FolderNames.Count == 0;

    [GeneratedRegex("""(?<neg>-)?(?:(?<key>[a-zA-Z_]+):)?(?:"(?<val>[^"]*)"?|(?<val>\S+))""")]
    private static partial Regex Token();

    public static MailQuery Parse(string text)
    {
        var q = new MailQuery();
        var positive = new List<string>();
        var negative = new List<string>();

        foreach (Match m in Token().Matches(text ?? ""))
        {
            var key = m.Groups["key"].Success ? m.Groups["key"].Value.ToLowerInvariant() : "";
            var val = m.Groups["val"].Value.Trim();
            var neg = m.Groups["neg"].Success;
            var quoted = m.Value.Contains('"');
            if (val.Length == 0) continue;

            if (key.Length > 0 && q.Filter(key, val, quoted, neg ? negative : positive)) continue;
            // Not a filter we know (e.g. "re:" in a subject): the whole thing is just words.
            var words = key.Length > 0 ? m.Value.TrimStart('-') : val;
            (neg ? negative : positive).Add(Phrase(words, prefix: !quoted));
        }

        if (positive.Count > 0)
        {
            var sb = new StringBuilder(string.Join(' ', positive));
            foreach (var n in negative) sb.Append(" NOT ").Append(n);
            q.Fts = sb.ToString();
        }
        return q;
    }

    /// <summary>Handles key:value. False if the key isn't a filter.</summary>
    private bool Filter(string key, string val, bool quoted, List<string> terms)
    {
        var v = val.ToLowerInvariant();
        switch (key)
        {
            case "from" when v is "contacts" or "contact" or "addressbook":
                FromContacts = true; return true;
            case "from":
                terms.Add("sender : " + Phrase(val, !quoted)); return true;
            case "to" or "cc":
                terms.Add("recipients : " + Phrase(val, !quoted)); return true;
            case "subject":
                terms.Add("subject : " + Phrase(val, !quoted)); return true;
            case "is":
                switch (v)
                {
                    case "unread" or "new": Unread = true; return true;
                    case "read" or "seen": Unread = false; return true;
                    case "flagged" or "starred": Flagged = true; return true;
                    case "unflagged" or "unstarred": Flagged = false; return true;
                    case "answered" or "replied": Answered = true; return true;
                }
                return false;
            case "has" when v.StartsWith("attach"):
                HasAttachment = true; return true;
            case "newer" or "newer_than" or "older" or "older_than":
                if (Age(v) is not { } age) return false;
                var since = DateTimeOffset.Now - age;
                if (key.StartsWith("newer")) After = since; else Before = since;
                return true;
            case "after" or "since" or "before":
                if (!DateTime.TryParse(val, CultureInfo.GetCultureInfo("en-IE"), DateTimeStyles.AssumeLocal, out var d)) return false;
                if (key == "before") Before = new DateTimeOffset(d.Date); else After = new DateTimeOffset(d.Date);
                return true;
            case "in" or "folder":
                switch (v)
                {
                    case "anywhere" or "any" or "all": Anywhere = true; return true;
                    case "inbox": Roles.Add(FolderRoles.Inbox); return true;
                    case "sent": Roles.Add(FolderRoles.Sent); return true;
                    case "drafts" or "draft": Roles.Add(FolderRoles.Drafts); return true;
                    case "archive" or "archived": Roles.Add(FolderRoles.Archive); return true;
                    case "junk" or "spam": Roles.Add(FolderRoles.Junk); return true;
                    case "trash" or "bin" or "deleted": Roles.Add(FolderRoles.Trash); return true;
                    default: FolderNames.Add(val); return true;
                }
        }
        return false;
    }

    private static TimeSpan? Age(string v)
    {
        var m = Regex.Match(v, @"^(\d+)([dwmy]?)$");
        if (!m.Success) return null;
        var n = int.Parse(m.Groups[1].Value);
        return m.Groups[2].Value switch
        {
            "w" => TimeSpan.FromDays(7 * n),
            "m" => TimeSpan.FromDays(30.44 * n),
            "y" => TimeSpan.FromDays(365.25 * n),
            _ => TimeSpan.FromDays(n),
        };
    }

    /// <summary>An FTS5 phrase: punctuation splits words just like the index does; prefix = match word starts.</summary>
    private static string Phrase(string s, bool prefix) => "\"" + s.Replace("\"", "") + "\"" + (prefix ? "*" : "");
}
