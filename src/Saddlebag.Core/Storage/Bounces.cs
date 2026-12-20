using System.Text.RegularExpressions;
using MimeKit;

namespace Saddlebag.Core.Storage;

/// <summary>One address a message couldn't be delivered to, as the delivery report gives it.</summary>
public sealed record BounceRecipient(string Recipient, string Status, string Diagnostic)
{
    /// <summary>The reason in plain words.</summary>
    public string Reason => Bounces.Explain(Status, Diagnostic);
}

/// <summary>A "couldn't deliver your message" report (RFC 3464), and which message of yours it is about.</summary>
public sealed record BounceReport(string? OriginalMessageId, string OriginalSubject, IReadOnlyList<BounceRecipient> Failed);

/// <summary>What the index knows about a bounce: the report, the message it's about, and who didn't get it.</summary>
public sealed record BounceInfo(long ReportId, string? OriginalMessageId, string OriginalSubject, string Recipient, string Status, string Diagnostic)
{
    public string Reason => Bounces.Explain(Status, Diagnostic);
}

public static partial class Bounces
{
    /// <summary>The failed recipients of a delivery report, or null if this isn't one (or nobody failed).</summary>
    public static BounceReport? Parse(MimeMessage m)
    {
        var dsn = m.BodyParts.OfType<MessageDeliveryStatus>().FirstOrDefault();
        if (dsn is null) return null;

        var failed = new List<BounceRecipient>();
        // The first group is about the whole report; one group per recipient follows.
        foreach (var group in dsn.StatusGroups.Skip(1))
        {
            if (!string.Equals(Value(group, "Action"), "failed", StringComparison.OrdinalIgnoreCase)) continue; // delayed, delivered, relayed
            var recipient = AfterType(Value(group, "Final-Recipient") ?? Value(group, "Original-Recipient"));
            if (recipient.Length == 0) continue;
            var diagnostic = AfterType(Value(group, "Diagnostic-Code"));
            failed.Add(new BounceRecipient(recipient, Value(group, "Status")?.Trim() ?? "", diagnostic));
        }
        if (failed.Count == 0) return null;

        // The returned message, or just its headers (text/rfc822-headers is read as a message too).
        var original = m.BodyParts.OfType<MessagePart>().Select(p => p.Message).FirstOrDefault(x => x is not null);
        return new BounceReport(original?.MessageId, original?.Subject ?? "", failed);
    }

    private static string? Value(HeaderList group, string field) =>
        group.FirstOrDefault(h => h.Field.Equals(field, StringComparison.OrdinalIgnoreCase))?.Value;

    /// <summary>"rfc822; someone@example.com" → "someone@example.com"; "smtp; 550 …" → "550 …" (one line).</summary>
    private static string AfterType(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var i = value.IndexOf(';');
        var rest = i >= 0 ? value[(i + 1)..] : value;
        return Spaces().Replace(rest, " ").Trim().Trim('<', '>');
    }

    /// <summary>
    /// Why it wasn't delivered, for someone who doesn't read SMTP codes. The status (5.1.1 and so on) says what kind
    /// of failure; the receiving server's own words often say more, so both are looked at.
    /// </summary>
    public static string Explain(string status, string diagnostic)
    {
        var d = diagnostic.ToLowerInvariant();
        bool S(string prefix) => status.StartsWith(prefix, StringComparison.Ordinal);

        if (S("5.7.25") || d.Contains("ptr record") || d.Contains("reverse dns") || d.Contains("reverse-dns"))
            return "Refused because your mail server's IP address has no proper reverse DNS (PTR) name. " +
                   "Gmail and others insist on it; the provider of that IP address has to set it.";
        if (S("5.7.26") || S("5.7.27") || d.Contains("dmarc") || d.Contains("unauthenticated") || d.Contains("spf"))
            return "Refused because it failed the checks that prove it really came from your domain (SPF/DKIM/DMARC).";
        if (d.Contains("nullmx") || d.Contains("does not accept mail"))
            return "That domain doesn't take email at all, so the address can't work.";
        if (S("5.1.2") || d.Contains("host not found") || d.Contains("domain not found") || d.Contains("no mx"))
            return "That domain doesn't exist or has no mail server. Check the part after the @.";
        if (S("5.1.1") || S("5.1.0") || S("5.1.10") || d.Contains("user unknown") || d.Contains("does not exist") ||
            d.Contains("no such user") || d.Contains("mailbox unavailable") || d.Contains("address rejected") || d.Contains("not found"))
            return "That address doesn't exist (or no longer does). Check it for a typing mistake.";
        if (S("5.2.2") || S("4.2.2") || d.Contains("quota") || d.Contains("mailbox full") || d.Contains("over quota"))
            return "Their mailbox is full.";
        if (S("5.3.4") || S("5.2.3") || d.Contains("too large") || d.Contains("size limit"))
            return "The message is too big for their mail server. Try smaller attachments, or a link instead.";
        if (S("5.7.1") || d.Contains("spam") || d.Contains("blocked") || d.Contains("blacklist") || d.Contains("blocklist"))
            return "Their mail server refused it, as possible spam or by its own rules.";
        if (S("5.4") || S("4.4"))
            return "Their mail server couldn't be found or reached, and your server gave up.";
        if (S("4."))
            return "Their mail server kept saying \"try again later\", and your server gave up.";
        return "Their mail server refused it.";
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

public sealed partial class MailIndex
{
    private static void CreateBounceSchema(Microsoft.Data.Sqlite.SqliteConnection c) => Exec(c, """
        -- "Couldn't deliver" reports, joined to your sent message by its Message-Id. Gone with the report.
        CREATE TABLE IF NOT EXISTS bounces(
          report_id INTEGER NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
          original TEXT,
          original_subject TEXT NOT NULL DEFAULT '',
          recipient TEXT NOT NULL,
          status TEXT NOT NULL DEFAULT '',
          diagnostic TEXT NOT NULL DEFAULT '',
          PRIMARY KEY(report_id, recipient));
        CREATE INDEX IF NOT EXISTS ix_bounces_original ON bounces(original);
        """);

    private static void AddBounce(Microsoft.Data.Sqlite.SqliteConnection c, long reportId, BounceReport report)
    {
        foreach (var f in report.Failed)
            Exec(c, """
                INSERT OR REPLACE INTO bounces(report_id, original, original_subject, recipient, status, diagnostic)
                VALUES($r, $o, $s, $to, $st, $d)
                """, ("$r", reportId), ("$o", report.OriginalMessageId), ("$s", report.OriginalSubject),
                ("$to", f.Recipient), ("$st", f.Status), ("$d", f.Diagnostic));
    }

    public void AddBounce(long reportId, BounceReport report)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        AddBounce(c, reportId, report);
        tx.Commit();
    }

    /// <summary>Who didn't get this message of yours (empty if it went everywhere, as far as we know).</summary>
    public List<BounceInfo> BouncesOf(string? messageId) =>
        string.IsNullOrEmpty(messageId) ? [] : ReadBounces("original = $x", messageId);

    /// <summary>What a delivery report says (empty if it isn't one).</summary>
    public List<BounceInfo> BounceReportOf(long reportId) => ReadBounces("report_id = $x", reportId);

    private List<BounceInfo> ReadBounces(string where, object value)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT report_id, original, original_subject, recipient, status, diagnostic FROM bounces WHERE {where} ORDER BY report_id DESC";
        cmd.Parameters.AddWithValue("$x", value);
        var list = new List<BounceInfo>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new BounceInfo(r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)));
        // A server that tried several times sends several reports: one line per address is enough.
        return list.GroupBy(b => b.Recipient, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
    }

    /// <summary>The first copy of a message with this Message-Id (your sent message, for a report).</summary>
    public MessageRow? FindByMessageId(string messageId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"""
            SELECT {RowColumns} FROM locations l
            JOIN messages m ON m.id = l.message_id JOIN folders f ON f.id = l.folder_id
            WHERE m.message_id = $x
            ORDER BY CASE f.role WHEN 'sent' THEN 0 WHEN 'all' THEN 2 ELSE 1 END LIMIT 1
            """;
        cmd.Parameters.AddWithValue("$x", messageId);
        return ReadRows(cmd).FirstOrDefault();
    }

    /// <summary>
    /// Mail that looks like a delivery report, for reading once when bounces are first looked for
    /// (new mail is checked as it's indexed). Returns nothing after the first time.
    /// </summary>
    public List<(long Id, string Blob)> BounceCandidatesOnce()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT OR IGNORE INTO meta(key, value) VALUES('bounces_scanned', '1')";
        if (cmd.ExecuteNonQuery() == 0) return [];
        cmd.CommandText = """
            SELECT id, blob FROM messages
            WHERE from_addr LIKE 'mailer-daemon@%' OR from_addr LIKE 'postmaster@%'
               OR subject LIKE '%undeliver%' OR subject LIKE '%delivery status notification%' OR subject LIKE '%returned mail%'
               OR subject LIKE '%delivery fail%' OR subject LIKE '%failure notice%' OR subject LIKE '%not delivered%'
               OR subject LIKE '%delivery has failed%'
            """;
        var list = new List<(long, string)>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add((r.GetInt64(0), r.GetString(1)));
        return list;
    }
}
