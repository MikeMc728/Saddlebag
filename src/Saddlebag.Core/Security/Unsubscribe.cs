using System.Net.Http;
using System.Text.RegularExpressions;
using MimeKit;

namespace Saddlebag.Core.Security;

/// <summary>How a mailing list says you can leave it (RFC 2369 List-Unsubscribe, RFC 8058 one-click).</summary>
public sealed record UnsubscribeInfo(Uri? Web, string? MailTo, bool OneClick)
{
    /// <summary>One-click POST, or a mail to the list: done inside Saddlebag without opening anything.</summary>
    public bool Automatic => (OneClick && Web is not null) || MailTo is not null;

    /// <summary>Who the list is, for "Unsubscribe from …": the sender's domain.</summary>
    public string ListKey { get; init; } = "";
}

public static class Unsubscribe
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 })
    {
        Timeout = TimeSpan.FromSeconds(20),
    };

    static Unsubscribe() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Saddlebag-Mail");

    /// <summary>Just the headers of a stored message (quick: the body isn't read), as a message to pass to Parse.</summary>
    public static MimeMessage LoadHeaders(string path)
    {
        using var s = File.OpenRead(path);
        var headers = new MimeParser(s, MimeFormat.Entity).ParseHeaders();
        var m = new MimeMessage();
        m.Headers.Clear();
        foreach (var h in headers) m.Headers.Add(h);
        return m;
    }

    /// <summary>The message's unsubscribe options, or null if it has none (or none that are safe to use).</summary>
    public static UnsubscribeInfo? Parse(MimeMessage m)
    {
        var header = m.Headers[HeaderId.ListUnsubscribe];
        if (string.IsNullOrWhiteSpace(header)) return null;

        Uri? web = null;
        string? mailto = null;
        foreach (Match x in Regex.Matches(header, @"<\s*([^>]+?)\s*>"))
        {
            var v = Regex.Replace(x.Groups[1].Value, @"\s+", "");
            if (mailto is null && v.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && v.Length > 8) mailto = v;
            // Only https: a plain-http unsubscribe can be read or changed on the way.
            else if (web is null && Uri.TryCreate(v, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps) web = u;
        }
        if (web is null && mailto is null) return null;

        var post = m.Headers["List-Unsubscribe-Post"] ?? "";
        var oneClick = web is not null && post.Replace(" ", "").Contains("List-Unsubscribe=One-Click", StringComparison.OrdinalIgnoreCase);
        var from = m.From.Mailboxes.FirstOrDefault()?.Address ?? "";
        return new UnsubscribeInfo(web, mailto, oneClick) { ListKey = MailCheck.OrgOf(MailCheck.DomainOf(from)) };
    }

    /// <summary>RFC 8058 one-click: POST "List-Unsubscribe=One-Click" to the link. True if the list accepted it.</summary>
    public static async Task<(bool Ok, string Detail)> OneClickAsync(Uri url, CancellationToken ct = default)
    {
        try
        {
            using var body = new FormUrlEncodedContent([new("List-Unsubscribe", "One-Click")]);
            using var res = await Http.PostAsync(url, body, ct);
            var code = (int)res.StatusCode;
            return (res.IsSuccessStatusCode, $"{code} {res.ReasonPhrase}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>The mail to send for a mailto: unsubscribe (to, subject and body from the link).</summary>
    public static MimeMessage BuildMail(string mailto, MailboxAddress from)
    {
        var rest = mailto["mailto:".Length..];
        var q = rest.IndexOf('?');
        var to = Uri.UnescapeDataString(q < 0 ? rest : rest[..q]);
        string subject = "unsubscribe", body = "unsubscribe";
        if (q >= 0)
        {
            foreach (var pair in rest[(q + 1)..].Split('&'))
            {
                var eq = pair.IndexOf('=');
                if (eq < 0) continue;
                var v = Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
                switch (pair[..eq].ToLowerInvariant())
                {
                    case "subject" when v.Length > 0: subject = v; break;
                    case "body" when v.Length > 0: body = v; break;
                }
            }
        }
        var msg = new MimeMessage();
        msg.From.Add(from);
        msg.To.AddRange(InternetAddressList.Parse(to));
        msg.Subject = subject;
        msg.Body = new TextPart("plain") { Text = body };
        return msg;
    }
}
