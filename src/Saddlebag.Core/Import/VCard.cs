using System.Text;
using Saddlebag.Core.Storage;

namespace Saddlebag.Core.Import;

/// <summary>Just enough vCard (3.0/4.0) to move contacts in and out.</summary>
public static class VCard
{
    public static List<Contact> ParseFile(string text, string book)
    {
        var list = new List<Contact>();
        var sb = new StringBuilder();
        foreach (var line in Unfold(text))
        {
            if (line.StartsWith("BEGIN:VCARD", StringComparison.OrdinalIgnoreCase)) sb.Clear();
            sb.AppendLine(line);
            if (line.StartsWith("END:VCARD", StringComparison.OrdinalIgnoreCase))
            {
                var c = new Contact { Book = book };
                Fill(c, sb.ToString());
                if (c.DisplayName == "(no name)") c.DisplayName = ""; // written that way by older versions
                // Anything with something in it: a phone-only contact is still a contact.
                if (c.Emails.Count > 0 || c.Phones.Count > 0 || c.BestName != "(no name)" || c.Nickname.Length > 0 || c.Organization.Length > 0 || c.Notes.Length > 0)
                    list.Add(c);
            }
        }
        return list;
    }

    public static void Fill(Contact c, string vcard)
    {
        foreach (var line in Unfold(vcard))
        {
            var colon = FindValueColon(line);
            if (colon < 0) continue;
            var head = line[..colon];
            var value = line[(colon + 1)..];
            var parts = head.Split(';');
            var name = parts[0];
            var dot = name.IndexOf('.');
            if (dot >= 0) name = name[(dot + 1)..]; // item1.EMAIL
            var type = TypeOf(parts.Skip(1));

            switch (name.ToUpperInvariant())
            {
                case "FN": c.DisplayName = Unescape(value); break;
                case "N":
                    var n = SplitStructured(value);
                    if (n.Count > 0) c.LastName = n[0];
                    if (n.Count > 1) c.FirstName = n[1];
                    break;
                case "NICKNAME": c.Nickname = Unescape(value); break;
                case "ORG": c.Organization = SplitStructured(value).FirstOrDefault() ?? ""; break;
                case "NOTE": c.Notes = Unescape(value); break;
                case "UID": c.SourceUid ??= Unescape(value); break;
                case "EMAIL":
                    var e = Unescape(value).Trim();
                    if (e.Length > 0 && !c.Emails.Contains(e, StringComparer.OrdinalIgnoreCase)) c.Emails.Add(e);
                    break;
                case "TEL":
                    var t = Unescape(value).Trim();
                    if (t.StartsWith("tel:", StringComparison.OrdinalIgnoreCase)) t = t[4..];
                    if (t.Length > 0) c.Phones.Add(string.IsNullOrWhiteSpace(type) ? t : $"{Label(type)}: {t}");
                    break;
            }
        }
    }

    public static string Write(IEnumerable<Contact> contacts)
    {
        var sb = new StringBuilder();
        foreach (var c in contacts)
        {
            sb.Append("BEGIN:VCARD\r\nVERSION:3.0\r\n");
            // FN must be there; for a contact without a name, use what there is rather than "(no name)".
            var fn = c.BestName != "(no name)" ? c.BestName
                : new[] { c.Nickname, c.Organization, c.Phones.FirstOrDefault() ?? "" }.FirstOrDefault(s => s.Length > 0) ?? "";
            sb.Append("FN:").Append(Escape(fn)).Append("\r\n");
            sb.Append("N:").Append(Escape(c.LastName)).Append(';').Append(Escape(c.FirstName)).Append(";;;\r\n");
            if (c.Nickname.Length > 0) sb.Append("NICKNAME:").Append(Escape(c.Nickname)).Append("\r\n");
            if (c.Organization.Length > 0) sb.Append("ORG:").Append(Escape(c.Organization)).Append("\r\n");
            foreach (var e in c.Emails) sb.Append("EMAIL;TYPE=INTERNET:").Append(Escape(e)).Append("\r\n");
            foreach (var p in c.Phones)
            {
                var i = p.IndexOf(": ", StringComparison.Ordinal);
                if (i > 0) sb.Append("TEL;TYPE=").Append(p[..i].ToUpperInvariant() == "MOBILE" ? "CELL" : p[..i].ToUpperInvariant())
                             .Append(':').Append(Escape(p[(i + 2)..])).Append("\r\n");
                else sb.Append("TEL:").Append(Escape(p)).Append("\r\n");
            }
            if (c.Notes.Length > 0) sb.Append("NOTE:").Append(Escape(c.Notes)).Append("\r\n");
            sb.Append("END:VCARD\r\n");
        }
        return sb.ToString();
    }

    /// <summary>One card with a UID, for a contacts server.</summary>
    public static string WriteOne(Contact c, string uid)
    {
        var card = Write([c]);
        return card.Replace("VERSION:3.0\r\n", "VERSION:3.0\r\nUID:" + Escape(uid) + "\r\n");
    }

    /// <summary>A card read from a server, as a contact (in the given book).</summary>
    public static Contact ParseOne(string card, string book)
    {
        var c = new Contact { Book = book };
        Fill(c, card);
        if (c.DisplayName == "(no name)") c.DisplayName = "";
        return c;
    }

    /// <summary>
    /// The server's card with the fields Saddlebag edits (name, nickname, organisation, emails, phones, note)
    /// replaced by the contact's, and everything else kept as it was: photos, addresses, birthdays, groups...
    /// An email or phone that is still there keeps its original line (and so its type and order details).
    /// </summary>
    public static string Merge(string card, Contact c)
    {
        var fresh = Unfold(WriteOne(c, "x")).ToList();
        var kept = new List<string>();
        string? oldN = null, oldOrg = null;
        var oldEmails = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var oldPhones = new Dictionary<string, string>();
        foreach (var line in Unfold(card))
        {
            if (line.Length == 0) continue;
            var colon = FindValueColon(line);
            var name = colon < 0 ? line : line[..colon].Split(';')[0];
            var dot = name.IndexOf('.');
            var bare = (dot >= 0 ? name[(dot + 1)..] : name).ToUpperInvariant();
            var value = colon < 0 ? "" : line[(colon + 1)..];
            switch (bare)
            {
                case "BEGIN" or "END": continue;
                case "FN" or "NICKNAME" or "NOTE": continue;
                case "N": oldN = value; continue;
                case "ORG": oldOrg = value; continue;
                case "EMAIL": oldEmails.TryAdd(Unescape(value).Trim(), line); continue;
                case "TEL":
                    var t = Unescape(value).Trim();
                    if (t.StartsWith("tel:", StringComparison.OrdinalIgnoreCase)) t = t[4..];
                    oldPhones.TryAdd(Digits(t), line);
                    continue;
                default: kept.Add(line); break; // VERSION, UID, PHOTO, ADR, BDAY, X-..., item1.X-ABLabel and so on
            }
        }

        var sb = new StringBuilder("BEGIN:VCARD\r\n");
        foreach (var line in kept) sb.Append(line).Append("\r\n");
        foreach (var line in fresh)
        {
            var colon = FindValueColon(line);
            if (colon < 0) continue;
            var prop = line[..colon].Split(';')[0].ToUpperInvariant();
            var value = line[(colon + 1)..];
            switch (prop)
            {
                case "BEGIN" or "END" or "VERSION" or "UID": continue;
                case "N":
                    // Keep middle names, prefixes and suffixes from the server's copy.
                    var parts = SplitRaw(oldN ?? "");
                    var mine = SplitRaw(value);
                    while (parts.Count < 5) parts.Add("");
                    parts[0] = mine[0];
                    parts[1] = mine.Count > 1 ? mine[1] : "";
                    sb.Append("N:").Append(string.Join(";", parts)).Append("\r\n");
                    continue;
                case "ORG":
                    var org = SplitRaw(oldOrg ?? "");
                    if (org.Count == 0) org.Add("");
                    org[0] = value;
                    sb.Append("ORG:").Append(string.Join(";", org)).Append("\r\n");
                    continue;
                case "EMAIL":
                    sb.Append(oldEmails.TryGetValue(Unescape(value).Trim(), out var oldE) ? oldE : line).Append("\r\n");
                    continue;
                case "TEL":
                    // Same number written another way (087... / +353 87...): keep the server's line.
                    var digits = Digits(Unescape(value).Trim());
                    var oldT = oldPhones.TryGetValue(digits, out var exact) ? exact
                             : oldPhones.FirstOrDefault(p => SameNumber(p.Key, digits)).Value;
                    if (oldT is not null) oldPhones.Remove(oldPhones.First(p => p.Value == oldT).Key);
                    sb.Append(oldT ?? line).Append("\r\n");
                    continue;
                default:
                    sb.Append(line).Append("\r\n");
                    continue;
            }
        }
        if (!kept.Any(l => l.StartsWith("VERSION:", StringComparison.OrdinalIgnoreCase))) sb.Insert("BEGIN:VCARD\r\n".Length, "VERSION:3.0\r\n");
        return sb.Append("END:VCARD\r\n").ToString();
    }

    /// <summary>The UID line of a card, if it has one.</summary>
    public static string? UidOf(string card)
    {
        foreach (var line in Unfold(card))
            if (line.StartsWith("UID", StringComparison.OrdinalIgnoreCase) && FindValueColon(line) is var i and > 0 && line[..i].Split(';')[0].Equals("UID", StringComparison.OrdinalIgnoreCase))
                return Unescape(line[(i + 1)..]).Trim();
        return null;
    }

    /// <summary>A phone number reduced to its digits (and a leading +), for comparing numbers written differently.</summary>
    public static string Digits(string phone)
    {
        var i = phone.IndexOf(": ", StringComparison.Ordinal);
        if (i > 0 && !char.IsDigit(phone[0]) && phone[0] != '+') phone = phone[(i + 2)..]; // "Mobile: 087..."
        var sb = new StringBuilder();
        foreach (var ch in phone)
            if (char.IsDigit(ch) || (ch == '+' && sb.Length == 0)) sb.Append(ch);
        return sb.ToString();
    }

    /// <summary>Two numbers (digits only) that end the same way: 0871234567 and +353871234567.</summary>
    public static bool SameNumber(string a, string b)
    {
        if (a == b) return a.Length > 0;
        static string Tail(string d) => d.Length > 9 ? d[^9..] : d;
        return a.Length >= 9 && b.Length >= 9 && Tail(a) == Tail(b);
    }

    /// <summary>Splits a structured value on unescaped ';' without unescaping the parts.</summary>
    private static List<string> SplitRaw(string value)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length) { sb.Append(value[i]).Append(value[++i]); continue; }
            if (value[i] == ';') { parts.Add(sb.ToString()); sb.Clear(); continue; }
            sb.Append(value[i]);
        }
        parts.Add(sb.ToString());
        return parts;
    }

    /// <summary>"TYPE=pref,cell" / "CELL" (vCard 2.1) -> "cell"; ignores pref/internet/voice.</summary>
    private static string? TypeOf(IEnumerable<string> parameters)
    {
        foreach (var p in parameters)
        {
            var values = p.StartsWith("TYPE=", StringComparison.OrdinalIgnoreCase) ? p[5..].Trim('"')
                       : p.Contains('=') ? null : p;
            if (values is null) continue;
            foreach (var v in values.Split(','))
                if (v.Length > 0 && v.ToUpperInvariant() is not ("PREF" or "INTERNET" or "VOICE" or "X400"))
                    return v;
        }
        return null;
    }

    private static string Label(string type) => type.ToUpperInvariant() switch
    {
        "CELL" or "MOBILE" => "Mobile",
        "HOME" => "Home",
        "WORK" => "Work",
        "FAX" => "Fax",
        "PAGER" => "Pager",
        _ => char.ToUpperInvariant(type[0]) + type[1..].ToLowerInvariant(),
    };

    private static IEnumerable<string> Unfold(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var current = new StringBuilder();
        foreach (var l in lines)
        {
            if ((l.StartsWith(' ') || l.StartsWith('\t')) && current.Length > 0) { current.Append(l, 1, l.Length - 1); continue; }
            if (current.Length > 0) yield return current.ToString();
            current.Clear().Append(l);
        }
        if (current.Length > 0) yield return current.ToString();
    }

    private static int FindValueColon(string line)
    {
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') quoted = !quoted;
            else if (line[i] == ':' && !quoted) return i;
        }
        return -1;
    }

    private static List<string> SplitStructured(string value)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length) { sb.Append(value[i]).Append(value[++i]); continue; }
            if (value[i] == ';') { parts.Add(Unescape(sb.ToString())); sb.Clear(); continue; }
            sb.Append(value[i]);
        }
        parts.Add(Unescape(sb.ToString()));
        return parts;
    }

    private static string Unescape(string s) =>
        s.Replace("\\n", "\n").Replace("\\N", "\n").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\");

    private static string Escape(string s) =>
        s.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r\n", "\\n").Replace("\n", "\\n");
}
