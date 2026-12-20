using System.Net;
using System.Text.RegularExpressions;

namespace Saddlebag.Core.Security;

/// <summary>A link whose visible text names one site while it really goes to another.</summary>
public sealed record LinkMismatch(string Href, string Shown, string ShownHost, string RealHost);

/// <summary>Finds deceptive links in a message's HTML ("paypal.com" that really goes to evil.example).</summary>
public static partial class LinkCheck
{
    /// <summary>Links (by href) whose text is a web address on a different organisation than the real target.</summary>
    public static Dictionary<string, LinkMismatch> FindMismatches(string? html)
    {
        var found = new Dictionary<string, LinkMismatch>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(html)) return found;
        foreach (Match m in Anchor().Matches(html))
        {
            var href = WebUtility.HtmlDecode(m.Groups["href"].Value).Trim();
            if (!Uri.TryCreate(href, UriKind.Absolute, out var target) || target.Scheme is not ("http" or "https")) continue;
            var text = WebUtility.HtmlDecode(Tags().Replace(m.Groups["text"].Value, "")).Trim().Trim('<', '>', '[', ']', '(', ')');
            var shown = ShownHost(text);
            if (shown is null) continue;
            var real = target.IdnHost.ToLowerInvariant();
            if (MailCheck.SameOrg(MailCheck.OrgOf(shown), MailCheck.OrgOf(real))) continue;
            found.TryAdd(target.AbsoluteUri, new LinkMismatch(target.AbsoluteUri, text, shown, real));
        }
        return found;
    }

    /// <summary>The host a link's text claims, if the text is a web address ("www.x.com", "https://x.com/y").</summary>
    private static string? ShownHost(string text)
    {
        if (text.Length is < 4 or > 200 || text.Contains(' ')) return null;
        var m = WebAddress().Match(text);
        if (!m.Success) return null;
        var host = m.Groups["host"].Value.ToLowerInvariant().TrimEnd('.');
        // "file.pdf", "v2.0" and the like aren't web addresses.
        // Only real-looking endings: eBay seller names like "aps.germany" or "top.web" aren't addresses.
        var tld = host[(host.LastIndexOf('.') + 1)..];
        return (tld.Length == 2 && tld.All(char.IsLetter)) || CommonTlds.Contains(tld) ? host : null;
    }

    private static readonly HashSet<string> CommonTlds =
    [
        "com", "net", "org", "info", "biz", "edu", "gov", "mil", "int", "app", "dev", "io", "ai", "shop", "store", "online", "site",
        "xyz", "top", "club", "live", "tech", "cloud", "page", "link", "click", "email", "support", "help", "services", "bank",
        "pro", "mobi", "name", "news", "blog", "money", "finance", "today", "world", "website", "space", "life", "eu", "asia", "icu",
    ];

    /// <summary>A link straight to an IP address or a disguised international domain: worth a second look anywhere.</summary>
    public static bool IsOddHost(Uri u) => u.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 || u.IdnHost.Contains("xn--", StringComparison.Ordinal);

    /// <summary>
    /// The mismatches worth warning about: not a mailing service's click-tracking redirect, and not the sender's
    /// own organisation (newsletters routinely link "shop.com" via their tracker or another of their own sites).
    /// </summary>
    public static List<LinkMismatch> Suspicious(Dictionary<string, LinkMismatch> found, string? fromAddress) =>
        found.Values.Where(x => !IsClickTracker(x.RealHost) && !MailCheck.SameOrg(MailCheck.OrgOf(x.RealHost), MailCheck.OrgOf(MailCheck.DomainOf(fromAddress)))).ToList();

    /// <summary>Mailing services that rewrite links to count clicks; the link still ends up where it says.</summary>
    public static bool IsClickTracker(string host)
    {
        var org = MailCheck.OrgOf(host);
        return Trackers.Contains(org) || host.StartsWith("click.", StringComparison.Ordinal) || host.StartsWith("clicks.", StringComparison.Ordinal)
               || host.Contains(".ct.", StringComparison.Ordinal) || host.StartsWith("links.", StringComparison.Ordinal) || host.StartsWith("track.", StringComparison.Ordinal);
    }

    private static readonly HashSet<string> Trackers =
    [
        "sendgrid.net", "list-manage.com", "awstrack.me", "bloomreach.com", "silverpop.com", "xtremepush.com", "exacttarget.com",
        "mcsv.net", "mailchimp.com", "mandrillapp.com", "sparkpostmail.com", "mailgun.org", "mailgun.net", "createsend.com", "createsend1.com",
        "cmail19.com", "cmail20.com", "constantcontact.com", "rs6.net", "klaviyo.com", "klclick.com", "klclick1.com", "klclick2.com", "klclick3.com",
        "braze.com", "brazeemail.com", "sailthru.com", "emarsys.net", "hubspotlinks.com", "hs-sites.com", "hubspotemail.net", "mktomail.com",
        "mkt.com", "marketo.com", "eloqua.com", "en25.com", "salesforce.com", "pardot.com", "customeriomail.com", "customer.io",
        "substack.com", "beehiiv.com", "convertkit-mail.com", "ck.page", "mailerlite.com", "mlsend.com", "sendinblue.com", "brevo.com",
        "sib.email", "mjt.lu", "mailjet.com", "aweber.com", "getresponse.com", "postmarkapp.com", "pstmrk.it", "mailtrack.io", "trk.klclick.com",
        "safelinks.protection.outlook.com", "urldefense.com", "urldefense.proofpoint.com", "doubleclick.net", "google.com", "linkedin.com",
        "customerminds.com", "circulator.com", "selligent.com", "emsend.com", "dotdigital.com", "dmtrk.net", "e2ma.net", "acoustic.co",
    ];

    [GeneratedRegex(@"<a\b[^>]*?\bhref\s*=\s*([""'])(?<href>.*?)\1[^>]*>(?<text>.*?)</a\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Anchor();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"^(?:https?://)?(?<host>(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,24})\.?(?::\d+)?(?:[/?#]\S*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex WebAddress();
}
