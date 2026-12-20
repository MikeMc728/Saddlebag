using System.Text;
using System.Text.RegularExpressions;
using MimeKit;

namespace Saddlebag.Core.Calendar;

public sealed record Attendee(string Email, string? Name, string? Status);

/// <summary>
/// A calendar invitation (iCalendar, RFC 5545) carried in an email (iMIP, RFC 6047): what, when, where,
/// who, and what kind of message it is (REQUEST = invite, CANCEL, REPLY = someone answered, PUBLISH = FYI).
/// </summary>
public sealed class Invite
{
    public string Method { get; init; } = "PUBLISH";
    public string Uid { get; init; } = "";
    public int Sequence { get; init; }
    public string Summary { get; init; } = "";
    public string? Location { get; init; }
    public string? Description { get; init; }
    public DateTime? Start { get; init; }
    public DateTime? End { get; init; }
    public bool AllDay { get; init; }
    public string? OrganizerEmail { get; init; }
    public string? OrganizerName { get; init; }
    public List<Attendee> Attendees { get; init; } = new();
    public bool Cancelled => Method == "CANCEL" || Status == "CANCELLED";
    public string? Status { get; init; }
    /// <summary>The raw VCALENDAR text, for "Add to calendar".</summary>
    public string Raw { get; init; } = "";

    /// <summary>"Thu 30 Dec 2021, 11:38 – 12:00" in local time.</summary>
    public string WhenText
    {
        get
        {
            if (Start is not { } s) return "";
            if (AllDay)
            {
                var lastDay = End is { } e && e.Date > s.Date ? e.Date.AddDays(-1) : s.Date;
                return lastDay > s.Date ? $"{s:ddd d MMM} – {lastDay:ddd d MMM yyyy} (all day)" : $"{s:dddd d MMMM yyyy} (all day)";
            }
            if (End is not { } end) return $"{s:dddd d MMMM yyyy, HH:mm}";
            return end.Date == s.Date ? $"{s:dddd d MMMM yyyy, HH:mm} – {end:HH:mm}" : $"{s:ddd d MMM, HH:mm} – {end:ddd d MMM yyyy, HH:mm}";
        }
    }

    /// <summary>The message's calendar part, if any (text/calendar, or an .ics attachment).</summary>
    public static Invite? From(MimeMessage m)
    {
        var part = m.BodyParts.OfType<MimePart>().FirstOrDefault(p => p.ContentType.IsMimeType("text", "calendar"))
                   ?? m.BodyParts.OfType<MimePart>().FirstOrDefault(p => (p.FileName ?? "").EndsWith(".ics", StringComparison.OrdinalIgnoreCase));
        if (part?.Content is null) return null;
        try
        {
            using var ms = new MemoryStream();
            part.Content.DecodeTo(ms);
            var charset = part.ContentType.Charset;
            var enc = charset is null ? Encoding.UTF8 : (TryEncoding(charset) ?? Encoding.UTF8);
            return Parse(enc.GetString(ms.ToArray()));
        }
        catch (Exception) { return null; }
    }

    public static Invite? Parse(string ics)
    {
        // Unfold continuation lines (a line starting with a space or tab continues the previous one).
        var lines = Regex.Replace(ics, @"\r?\n[ \t]", "").Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        string method = "PUBLISH";
        var ev = new Dictionary<string, List<(Dictionary<string, string> Params, string Value)>>(StringComparer.OrdinalIgnoreCase);
        int depth = 0; bool inEvent = false, done = false;
        foreach (var line in lines)
        {
            if (line.Length == 0) continue;
            var (name, pars, value) = Split(line);
            if (name == "BEGIN") { depth++; if (value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase) && !done) inEvent = true; continue; }
            if (name == "END") { depth--; if (value.Equals("VEVENT", StringComparison.OrdinalIgnoreCase) && inEvent) { inEvent = false; done = true; } continue; }
            if (!inEvent && name == "METHOD") method = value.Trim().ToUpperInvariant();
            if (inEvent)
            {
                if (!ev.TryGetValue(name, out var list)) ev[name] = list = new();
                list.Add((pars, value));
            }
        }
        if (!done && ev.Count == 0) return null;

        string? One(string key) => ev.TryGetValue(key, out var l) ? Unescape(l[0].Value) : null;
        var (start, allDay) = ev.TryGetValue("DTSTART", out var ds) ? ParseDate(ds[0].Params, ds[0].Value) : (null, false);
        var (end, _) = ev.TryGetValue("DTEND", out var de) ? ParseDate(de[0].Params, de[0].Value) : (null, false);
        if (end is null && start is not null && One("DURATION") is { } dur && TryDuration(dur, out var span)) end = start + span;

        var organizer = ev.TryGetValue("ORGANIZER", out var org) ? org[0] : default;
        var attendees = ev.TryGetValue("ATTENDEE", out var att)
            ? att.Select(a => new Attendee(Mailto(a.Value), a.Params.GetValueOrDefault("CN")?.Trim('"'), a.Params.GetValueOrDefault("PARTSTAT"))).Where(a => a.Email.Length > 0).ToList()
            : new();

        return new Invite
        {
            Method = method,
            Uid = One("UID") ?? "",
            Sequence = int.TryParse(One("SEQUENCE"), out var seq) ? seq : 0,
            Summary = One("SUMMARY") ?? "(no title)",
            Location = One("LOCATION"),
            Description = One("DESCRIPTION"),
            Status = One("STATUS")?.ToUpperInvariant(),
            Start = start, End = end, AllDay = allDay,
            OrganizerEmail = organizer.Value is { } ov ? Mailto(ov) : null,
            OrganizerName = organizer.Params?.GetValueOrDefault("CN")?.Trim('"'),
            Attendees = attendees,
            Raw = ics,
        };
    }

    /// <summary>
    /// The reply to send the organiser (iMIP REPLY): "Accepted: …" with a text/calendar part saying so.
    /// </summary>
    public MimeMessage BuildReply(MailboxAddress me, string partStat)
    {
        var word = partStat switch { "ACCEPTED" => "Accepted", "TENTATIVE" => "Tentatively accepted", _ => "Declined" };
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'");
        var sb = new StringBuilder();
        void L(string s) => sb.Append(Fold(s)).Append("\r\n");
        L("BEGIN:VCALENDAR"); L("PRODID:-//Saddlebag//Mail//EN"); L("VERSION:2.0"); L("METHOD:REPLY");
        L("BEGIN:VEVENT");
        L("UID:" + Uid);
        L("SEQUENCE:" + Sequence);
        L("DTSTAMP:" + stamp);
        if (Start is { } s) L(AllDay ? $"DTSTART;VALUE=DATE:{s:yyyyMMdd}" : $"DTSTART:{s.ToUniversalTime():yyyyMMdd'T'HHmmss'Z'}");
        if (End is { } e) L(AllDay ? $"DTEND;VALUE=DATE:{e:yyyyMMdd}" : $"DTEND:{e.ToUniversalTime():yyyyMMdd'T'HHmmss'Z'}");
        L("SUMMARY:" + Escape(Summary));
        if (OrganizerEmail is { } oe) L($"ORGANIZER{(OrganizerName is { } on ? $";CN=\"{on}\"" : "")}:mailto:{oe}");
        L($"ATTENDEE;PARTSTAT={partStat}{(string.IsNullOrEmpty(me.Name) ? "" : $";CN=\"{me.Name}\"")}:mailto:{me.Address}");
        L("END:VEVENT"); L("END:VCALENDAR");

        var msg = new MimeMessage();
        msg.From.Add(me);
        msg.To.Add(new MailboxAddress(OrganizerName ?? "", OrganizerEmail ?? throw new InvalidOperationException("The invitation doesn't say who sent it.")));
        msg.Subject = $"{word}: {Summary}";
        var text = new TextPart("plain") { Text = $"{me.Name} {word.ToLowerInvariant()} this invitation.\r\n\r\n{Summary}\r\n{WhenText}" };
        var cal = new TextPart("calendar") { Text = sb.ToString() };
        cal.ContentType.Parameters.Add("method", "REPLY");
        cal.ContentType.Charset = "utf-8";
        msg.Body = new MultipartAlternative { text, cal };
        return msg;
    }

    // ------------------------------------------------------------- parsing helpers

    private static (string Name, Dictionary<string, string> Params, string Value) Split(string line)
    {
        // NAME;PARAM=x;PARAM="a:b":value  (a colon inside quotes isn't the separator)
        int colon = -1; bool q = false;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') q = !q;
            else if (line[i] == ':' && !q) { colon = i; break; }
        }
        if (colon < 0) return (line.ToUpperInvariant(), new(), "");
        var head = line[..colon].Split(';');
        var pars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in head.Skip(1))
        {
            var eq = p.IndexOf('=');
            if (eq > 0) pars[p[..eq]] = p[(eq + 1)..];
        }
        return (head[0].ToUpperInvariant(), pars, line[(colon + 1)..]);
    }

    private static (DateTime?, bool AllDay) ParseDate(Dictionary<string, string> pars, string value)
    {
        value = value.Trim();
        if (value.Length == 8 || pars.GetValueOrDefault("VALUE")?.Equals("DATE", StringComparison.OrdinalIgnoreCase) == true)
            return DateTime.TryParseExact(value[..8], "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var d) ? (d, true) : (null, false);
        var utc = value.EndsWith('Z');
        if (!DateTime.TryParseExact(value.TrimEnd('Z'), ["yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmm"], null, System.Globalization.DateTimeStyles.None, out var t))
            return (null, false);
        if (utc) return (DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime(), false);
        if (pars.GetValueOrDefault("TZID")?.Trim('"') is { Length: > 0 } tzid && FindZone(tzid) is { } zone)
        {
            try { return (TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(t, DateTimeKind.Unspecified), zone, TimeZoneInfo.Local), false); }
            catch (ArgumentException) { }
        }
        return (t, false); // floating time: as written, in local time
    }

    /// <summary>Windows names ("GMT Standard Time"), IANA names ("Europe/Dublin"), and Outlook's quoted variants.</summary>
    private static TimeZoneInfo? FindZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception) { }
        var m = Regex.Match(id, @"[A-Za-z]+/[A-Za-z_]+");
        if (m.Success) { try { return TimeZoneInfo.FindSystemTimeZoneById(m.Value); } catch (Exception) { } }
        return null;
    }

    private static bool TryDuration(string s, out TimeSpan span)
    {
        span = TimeSpan.Zero;
        var m = Regex.Match(s.Trim(), @"^P(?:(\d+)W)?(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?$");
        if (!m.Success) return false;
        int G(int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value) : 0;
        span = new TimeSpan(G(1) * 7 + G(2), G(3), G(4), G(5));
        return true;
    }

    private static string Mailto(string v) => Regex.Replace(v.Trim(), "^mailto:", "", RegexOptions.IgnoreCase).Trim();

    private static string Unescape(string v) => v.Replace("\\n", "\n").Replace("\\N", "\n").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\");

    private static string Escape(string v) => v.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\n", "\\n");

    /// <summary>Lines longer than 75 octets continue on the next line after a space.</summary>
    private static string Fold(string line)
    {
        if (Encoding.UTF8.GetByteCount(line) <= 75) return line;
        var sb = new StringBuilder();
        int count = 0;
        foreach (var ch in line)
        {
            var n = Encoding.UTF8.GetByteCount(ch.ToString());
            if (count + n > 74) { sb.Append("\r\n "); count = 1; }
            sb.Append(ch);
            count += n;
        }
        return sb.ToString();
    }

    private static Encoding? TryEncoding(string name)
    {
        try { return Encoding.GetEncoding(name); } catch (Exception) { return null; }
    }
}
