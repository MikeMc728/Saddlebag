using System.Text;
using System.Text.RegularExpressions;
using MimeKit;
using MimeKit.Text;

namespace Saddlebag.Core.Storage;

/// <summary>The fields Saddlebag indexes for each message, pulled out of the raw .eml.</summary>
public sealed class ParsedMessage
{
    public string? MessageId { get; init; }
    public string Subject { get; init; } = "";
    public string FromName { get; init; } = "";
    public string FromAddress { get; init; } = "";
    public string ToText { get; init; } = "";
    public string CcText { get; init; } = "";
    public DateTimeOffset Date { get; init; }
    public bool HasAttachments { get; init; }
    public string Preview { get; init; } = "";
    public string BodyText { get; init; } = "";
    public string? InReplyTo { get; init; }
    public string References { get; init; } = "";
    public string ThreadKey { get; init; } = "";
    public IReadOnlyList<MailboxAddress> AllAddresses { get; init; } = [];
    /// <summary>Set when this is a "couldn't deliver your message" report.</summary>
    public BounceReport? Bounce { get; init; }
}

public static partial class MessageParser
{
    private const int MaxIndexedBody = 200_000;

    public static MimeMessage Load(byte[] raw)
    {
        using var ms = new MemoryStream(raw, writable: false);
        return MimeMessage.Load(ms);
    }

    /// <param name="fallbackDate">
    /// Used when the message has no usable Date header and no Received line to go by:
    /// the IMAP server's arrival time, or a date known from an import.
    /// </param>
    public static ParsedMessage Parse(byte[] raw, DateTimeOffset? fallbackDate = null) => Parse(Load(raw), fallbackDate);

    /// <summary>
    /// The best date for a message: its Date header; else when our mail server received it
    /// (the newest Received line); else the caller's fallback; else now.
    /// </summary>
    public static DateTimeOffset BestDate(MimeMessage m, DateTimeOffset? fallbackDate = null) =>
        BestDate(m.Headers, fallbackDate);

    /// <summary>Whether the headers carry a usable Date of their own.</summary>
    public static bool HasOwnDate(HeaderList headers) =>
        headers[HeaderId.Date] is { } d && MimeKit.Utils.DateUtils.TryParse(d, out var date) && date.Year >= 1980;

    public static DateTimeOffset BestDate(HeaderList headers, DateTimeOffset? fallbackDate = null)
    {
        if (headers[HeaderId.Date] is { } d && MimeKit.Utils.DateUtils.TryParse(d, out var date) && date.Year >= 1980) return date;
        foreach (var h in headers.Where(h => h.Id == MimeKit.HeaderId.Received))
        {
            var semi = h.Value.LastIndexOf(';');
            if (semi >= 0 && MimeKit.Utils.DateUtils.TryParse(h.Value[(semi + 1)..].Trim(), out var received) && received.Year >= 1980)
                return received;
        }
        return fallbackDate ?? DateTimeOffset.Now;
    }

    public static ParsedMessage Parse(MimeMessage m, DateTimeOffset? fallbackDate = null)
    {
        var from = m.From.Mailboxes.FirstOrDefault() ?? m.Sender;
        var body = GetPlainText(m);
        var preview = Whitespace().Replace(body, " ").Trim();
        if (preview.Length > 240) preview = preview[..240];

        var refs = m.References?.ToList() ?? [];
        var root = refs.FirstOrDefault() ?? m.InReplyTo ?? m.MessageId ?? Guid.NewGuid().ToString("N");

        return new ParsedMessage
        {
            MessageId = m.MessageId,
            Subject = m.Subject ?? "",
            FromName = from?.Name ?? "",
            FromAddress = from?.Address ?? "",
            ToText = Join(m.To),
            CcText = Join(m.Cc),
            Date = BestDate(m, fallbackDate),
            HasAttachments = m.Attachments.Any(),
            Preview = preview,
            BodyText = body.Length > MaxIndexedBody ? body[..MaxIndexedBody] : body,
            InReplyTo = m.InReplyTo,
            References = string.Join(' ', refs),
            ThreadKey = root.Trim('<', '>'),
            AllAddresses = m.From.Mailboxes.Concat(m.To.Mailboxes).Concat(m.Cc.Mailboxes).ToList(),
            Bounce = TryBounce(m),
        };
    }

    /// <summary>A delivery report never stops a message being indexed.</summary>
    private static BounceReport? TryBounce(MimeMessage m)
    {
        try { return Bounces.Parse(m); }
        catch (Exception) { return null; }
    }

    public static string GetPlainText(MimeMessage m)
    {
        try
        {
            var text = m.TextBody;
            if (!string.IsNullOrWhiteSpace(text)) return text;
            var html = m.HtmlBody;
            if (!string.IsNullOrWhiteSpace(html)) return HtmlToText(html);
        }
        catch (Exception)
        {
            // Malformed bodies shouldn't stop indexing; the header fields are enough.
        }
        return "";
    }

    public static string HtmlToText(string html)
    {
        var converter = new HtmlToText();
        return converter.Convert(html);
    }

    private static string Join(InternetAddressList list)
    {
        var sb = new StringBuilder();
        foreach (var mb in list.Mailboxes)
        {
            if (sb.Length > 0) sb.Append(", ");
            sb.Append(string.IsNullOrWhiteSpace(mb.Name) ? mb.Address : $"{mb.Name} <{mb.Address}>");
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
