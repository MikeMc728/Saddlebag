using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using MimeKit;
using MimeKit.Text;

namespace Saddlebag.Core.Rendering;

public sealed record AttachmentInfo(int Index, string FileName, string ContentType, long Size, MimeEntity Entity);

/// <param name="HasHiddenImages">Images (embedded or remote) were held back; the reader offers "Show images".</param>
public sealed record RenderedMessage(string Html, bool HasHiddenImages, IReadOnlyList<AttachmentInfo> Attachments, bool IsPlainText);

/// <summary>
/// Turns a stored message into a self-contained HTML page for the reader:
/// inline (cid:) images become data: URIs, remote content is blocked by a
/// Content-Security-Policy unless the user allows it, and scripts never run.
/// </summary>
public static partial class MessageRenderer
{
    /// <param name="allowRemote">Load images from the internet (they can tell the sender you opened the mail).</param>
    /// <param name="allowInline">Show images embedded in the message itself.</param>
    public static RenderedMessage Render(MimeMessage message, bool allowRemote, bool allowInline = true, bool darkPlainText = true)
    {
        var attachments = GetAttachments(message);
        string body;
        bool isPlain;

        string? html = null;
        try { html = message.HtmlBody; } catch (Exception) { }

        if (!string.IsNullOrWhiteSpace(html))
        {
            html = NotEditable(html);
            body = allowInline ? InlineCidImages(html, message) : html;
            isPlain = false;
        }
        else
        {
            string text = "";
            try { text = message.TextBody ?? ""; } catch (Exception) { }
            var converter = new TextToHtml { OutputHtmlFragment = true };
            body = "<div class=\"plain\">" + converter.Convert(text) + "</div>";
            isPlain = true;
        }

        var hasRemote = RemoteRef().IsMatch(body);
        var hasInline = InlineRef().IsMatch(body);
        var localImages = allowInline ? "data: cid:" : "";
        var imgSrc = (allowRemote ? localImages + " https: http:" : localImages).Trim() is { Length: > 0 } s ? s : "'none'";
        var styleSrc = allowRemote ? "'unsafe-inline' data: https: http:" : "'unsafe-inline' data:";
        var fontSrc = allowRemote ? "data: https: http:" : "data:";
        var csp = $"default-src 'none'; img-src {imgSrc}; style-src {styleSrc}; font-src {fontSrc}; media-src data:;";

        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\">");
        sb.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"").Append(csp).Append("\">");
        sb.Append("<meta name=\"referrer\" content=\"no-referrer\">");
        if (!(isPlain && darkPlainText)) sb.Append("<meta name=\"color-scheme\" content=\"light only\">");
        sb.Append("<style>");
        sb.Append("html,body{margin:0;padding:0;}");
        sb.Append("body{font-family:'Segoe UI',sans-serif;font-size:14px;word-wrap:break-word;}");
        if (isPlain && darkPlainText)
            sb.Append("body{background:#1f1f1f;color:#e6e6e6;} a{color:#6cb6ff;} .plain{padding:14px 18px;font-family:'Segoe UI',sans-serif;white-space:normal;} blockquote{border-left:3px solid #555;margin:0;padding-left:10px;color:#bbb;}");
        else
            // Mail that sets <html>/<body style="background-color:transparent"> gets those attributes merged onto our page,
            // which would show the dark reader behind dark text: the page itself stays white (the body keeps any colour it sets).
            sb.Append(":root{color-scheme:light;} html{background:#ffffff !important;} body{background:#ffffff;color:#111;} .wrap{padding:12px 16px;} img{max-width:100%;height:auto;}" +
                      // Plain text gets the same margin and quote bar as on the dark page (it had none here, text ran to the edge).
                      " .plain{padding:14px 18px;white-space:normal;} blockquote{border-left:3px solid #ccc;margin:0;padding-left:10px;color:#555;}");
        // Printing: a header block with who/when/what (hidden on screen, where the reader shows its own), black on white.
        sb.Append(".sb-print{display:none;} @media print{html,body{background:#fff!important;color:#000!important;} .sb-print{display:block;font-family:'Segoe UI',sans-serif;font-size:12px;color:#000;border-bottom:1px solid #999;padding:0 0 8px;margin:0 0 12px;} .sb-print h1{font-size:17px;margin:0 0 6px;} .sb-print div{margin:1px 0;} .plain,.wrap{padding:0!important;} a{color:#000!important;}}");
        sb.Append("</style></head><body>");
        sb.Append(PrintHeader(message));
        sb.Append(isPlain ? body : "<div class=\"wrap\">" + body + "</div>");
        sb.Append("</body></html>");

        var hidden = (hasRemote && !allowRemote) || (hasInline && !allowInline);
        return new RenderedMessage(sb.ToString(), hidden, attachments, isPlain);
    }

    private static string PrintHeader(MimeMessage m)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        static string List(InternetAddressList l) => string.Join(", ", l.Mailboxes.Select(x => x.Name is { Length: > 0 } ? $"{x.Name} <{x.Address}>" : x.Address));
        var sb = new StringBuilder("<div class=\"sb-print\">");
        sb.Append("<h1>").Append(E(m.Subject is { Length: > 0 } s ? s : "(no subject)")).Append("</h1>");
        sb.Append("<div><b>From:</b> ").Append(E(List(m.From))).Append("</div>");
        if (m.To.Count > 0) sb.Append("<div><b>To:</b> ").Append(E(List(m.To))).Append("</div>");
        if (m.Cc.Count > 0) sb.Append("<div><b>Cc:</b> ").Append(E(List(m.Cc))).Append("</div>");
        if (m.Date != default) sb.Append("<div><b>Date:</b> ").Append(E(m.Date.ToLocalTime().ToString("dddd d MMMM yyyy, HH:mm"))).Append("</div>");
        var files = GetAttachments(m);
        if (files.Count > 0) sb.Append("<div><b>Attached:</b> ").Append(E(string.Join(", ", files.Select(a => a.FileName)))).Append("</div>");
        return sb.Append("</div>").ToString();
    }

    public static List<AttachmentInfo> GetAttachments(MimeMessage message)
    {
        var list = new List<AttachmentInfo>();
        int i = 0;
        foreach (var entity in message.Attachments)
        {
            string name;
            long size = 0;
            if (entity is MessagePart mp)
            {
                name = (mp.Message?.Subject is { Length: > 0 } s ? s : "message") + ".eml";
            }
            else if (entity is MimePart part)
            {
                name = part.FileName ?? $"attachment{i + 1}";
                try { size = part.Content?.Stream is { CanSeek: true } st ? st.Length : 0; } catch (Exception) { }
                if (part.ContentTransferEncoding == ContentEncoding.Base64) size = size * 3 / 4;
            }
            else continue;
            list.Add(new AttachmentInfo(i++, Sanitize(name), entity.ContentType.MimeType, size, entity));
        }
        return list;
    }

    public static void SaveAttachment(AttachmentInfo a, string path)
    {
        using var fs = File.Create(path);
        if (a.Entity is MessagePart mp) mp.Message?.WriteTo(fs);
        else if (a.Entity is MimePart part) part.Content?.DecodeTo(fs);
    }

    /// <summary>Plain-text quote for replies.</summary>
    public static string QuoteHtml(MimeMessage original)
    {
        string? html = null;
        try { html = original.HtmlBody; } catch (Exception) { }
        if (string.IsNullOrWhiteSpace(html))
        {
            var text = original.TextBody ?? "";
            return new TextToHtml { OutputHtmlFragment = true }.Convert(text);
        }
        // Keep the body content only; drop scripts and the outer document.
        html = NotEditable(ScriptTag().Replace(html, ""));
        var m = BodyContent().Match(html);
        var inner = m.Success ? m.Groups[1].Value : html;
        return InlineCidImages(inner, original);
    }

    private static string InlineCidImages(string html, MimeMessage message)
    {
        if (!html.Contains("cid:", StringComparison.OrdinalIgnoreCase)) return html;
        var parts = message.BodyParts.OfType<MimePart>()
            .Where(p => !string.IsNullOrEmpty(p.ContentId))
            .GroupBy(p => p.ContentId!.Trim('<', '>'), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        return CidRef().Replace(html, m =>
        {
            var id = WebUtility.UrlDecode(m.Groups["id"].Value);
            if (!parts.TryGetValue(id, out var part)) return m.Value;
            using var ms = new MemoryStream();
            if (part.Content is null) return m.Value;
            try { part.Content.DecodeTo(ms); } catch (Exception) { return m.Value; }
            var uri = $"data:{part.ContentType.MimeType};base64,{Convert.ToBase64String(ms.ToArray())}";
            return m.Groups["pre"].Value + uri; // closing quote is still in the text after the match
        });
    }

    /// <summary>
    /// Removes contenteditable from the mail's tags. Some mail designers leave it in (SSE Airtricity's bills do):
    /// in the reader a click inside an editable part only places a cursor, so links there did nothing;
    /// in a reply quote, contenteditable="false" would make that part of the reply impossible to edit.
    /// </summary>
    public static string NotEditable(string html) =>
        html.Contains("contenteditable", StringComparison.OrdinalIgnoreCase) ? EditableAttr().Replace(html, "") : html;

    private static string Sanitize(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Length > 150 ? name[..150] : name;
    }

    [GeneratedRegex(@"(?<pre>(?:src|background)\s*=\s*(?<q>[""']?))cid:(?<id>[^""'\s>]+)", RegexOptions.IgnoreCase)]
    private static partial Regex CidRef();

    [GeneratedRegex(@"(?:src|background|srcset)\s*=\s*[""']?\s*(?:https?:)?//|url\(\s*[""']?\s*(?:https?:)?//", RegexOptions.IgnoreCase)]
    private static partial Regex RemoteRef();

    [GeneratedRegex(@"(?:src|background)\s*=\s*[""']?\s*(?:cid:|data:image)", RegexOptions.IgnoreCase)]
    private static partial Regex InlineRef();

    // The attribute (with or without a value) inside an opening tag only, not the same word in the text.
    [GeneratedRegex(@"(?<=<[a-z][^<>]*?)\s+contenteditable(?:\s*=\s*(?:""[^""]*""|'[^']*'|[^\s>]*))?", RegexOptions.IgnoreCase)]
    private static partial Regex EditableAttr();

    [GeneratedRegex(@"<script\b[^>]*>.*?</script\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptTag();

    [GeneratedRegex(@"<body\b[^>]*>(.*)</body\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex BodyContent();
}
