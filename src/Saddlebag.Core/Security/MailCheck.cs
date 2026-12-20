using System.Globalization;
using System.Text.RegularExpressions;
using MimeKit;

namespace Saddlebag.Core.Security;

public enum CheckLevel { Warning, Danger }

public sealed record CheckFinding(CheckLevel Level, string Text);

/// <summary>One "method=result" clause of an Authentication-Results header, e.g. dkim=pass header.d=example.com.</summary>
public sealed record AuthClause(string Method, string Result, string? Domain, string Raw);

/// <summary>What the receiving mail server recorded about where a message really came from.</summary>
public sealed class AuthResults
{
    /// <summary>The server that did the checks (the authserv-id), e.g. mx.google.com.</summary>
    public string? CheckedBy { get; init; }
    public IReadOnlyList<AuthClause> Clauses { get; init; } = [];
    public string? Spf { get; init; }
    public string? Dmarc { get; init; }
    /// <summary>The policy the sender's domain publishes (none, quarantine, reject); null when unknown or filled in by the receiving server.</summary>
    public string? DmarcPolicy { get; init; }
    /// <summary>Best DKIM result: pass if any signature passed, else the first result.</summary>
    public string? Dkim => Clauses.FirstOrDefault(c => c.Method == "dkim" && c.Result == "pass")?.Result
                           ?? Clauses.FirstOrDefault(c => c.Method == "dkim")?.Result;
    public IEnumerable<string> DkimDomains => Clauses.Where(c => c.Method == "dkim" && c.Result == "pass" && c.Domain is not null).Select(c => c.Domain!).Distinct();
    public bool Present => CheckedBy is not null;

    /// <summary>A valid signature from the sender's own organisation.</summary>
    public bool DkimPassFor(string domain) => DkimDomains.Any(d => MailCheck.SameOrg(d, domain));
}

/// <summary>
/// Looks for the signs of a forged or phishing message: failed authenticity checks, a sender
/// pretending to be you, look-alike domains, brand names on unrelated addresses, replies diverted
/// to webmail, and dangerous attachments. Nothing here depends on a particular mail provider.
/// </summary>
public sealed class MailCheck
{
    private readonly Func<IReadOnlyCollection<string>> _ownAddresses;
    private readonly Func<IReadOnlySet<string>> _knownDomains;

    /// <param name="ownAddresses">Every address of every account (to spot "from yourself" fakes).</param>
    /// <param name="knownDomains">Domains you regularly get mail from or have in contacts.</param>
    public MailCheck(Func<IReadOnlyCollection<string>> ownAddresses, Func<IReadOnlySet<string>> knownDomains)
    {
        _ownAddresses = ownAddresses;
        _knownDomains = knownDomains;
    }

    /// <param name="incoming">False for your own Sent and Drafts, which have no server checks to read.</param>
    /// <summary>
    /// Verified (DMARC, or DKIM for the From domain) and a sender you've had mail from before, not webmail;
    /// or your own mail. The same test the attachment rule uses.
    /// </summary>
    public bool IsTrustedSender(MimeMessage m)
    {
        var fromAddr = m.From.Mailboxes.FirstOrDefault()?.Address?.Trim() ?? "";
        var fromDomain = DomainOf(fromAddr);
        var fromOrg = OrgOf(fromDomain);
        var auth = ReadAuth(m);
        var authentic = auth.Dmarc == "pass" || auth.DkimPassFor(fromDomain);
        if (fromAddr.Length > 0 && _ownAddresses().Contains(fromAddr, StringComparer.OrdinalIgnoreCase)) return authentic || !auth.Present;
        return authentic && fromOrg.Length > 0 && !Freemail.Contains(fromOrg) && _knownDomains().Any(d => OrgOf(d) == fromOrg);
    }

    public List<CheckFinding> Analyze(MimeMessage m, bool incoming = true)
    {
        var found = new List<CheckFinding>();
        if (!incoming) return found;

        var from = m.From.Mailboxes.FirstOrDefault();
        var fromAddr = from?.Address?.Trim() ?? "";
        var fromDomain = DomainOf(fromAddr);
        var auth = ReadAuth(m);

        var own = _ownAddresses();
        var fromOrg = OrgOf(fromDomain);
        var authentic = auth.Dmarc == "pass" || auth.DkimPassFor(fromDomain);
        var knownSender = fromOrg.Length > 0 && _knownDomains().Any(d => OrgOf(d) == fromOrg);
        var fromSelf = fromAddr.Length > 0 && own.Contains(fromAddr, StringComparer.OrdinalIgnoreCase);

        // 1. The sender's domain says this message isn't theirs. Only an enforced policy counts:
        //    plenty of real senders fail DMARC on domains that publish p=none or no policy at all.
        if (auth.Dmarc == "fail" && auth.DmarcPolicy is "quarantine" or "reject")
            found.Add(new(CheckLevel.Danger,
                $"This message failed {fromDomain}'s authenticity check (DMARC). It may not really be from {fromDomain}."));
        else if (auth.Present && auth.Dmarc is null or "none" && auth.Spf is "fail" && !auth.DkimPassFor(fromDomain))
            found.Add(new(CheckLevel.Warning,
                $"Couldn't confirm this came from {fromDomain}: the server it came from isn't allowed to send for {fromDomain}, and it has no valid signature."));

        // 2. Pretends to come from one of your own addresses.
        if (fromSelf && auth.Present && !authentic && auth.Spf != "pass")
            found.Add(new(CheckLevel.Danger,
                $"This claims to be from your own address {fromAddr}, but it wasn't sent through your mail server. Scams often do this."));

        // 3. Display name showing a different address: "service@paypal.com" <x@elsewhere.example>.
        //    Relay services (Firefox Relay, Hide My Email…) and lists say "via" and do this legitimately.
        if (from?.Name is { Length: > 0 } name && AddressIn.Match(name) is { Success: true } shown &&
            !SameOrg(DomainOf(shown.Value), fromDomain) &&
            !Regex.IsMatch(name, @"\bvia\b", RegexOptions.IgnoreCase) && !Relays.Contains(fromOrg))
        {
            // Worst when the name borrows an address you'd trust (your own, a regular sender, a big brand).
            var shownOrg = OrgOf(DomainOf(shown.Value));
            var borrowed = own.Contains(shown.Value, StringComparer.OrdinalIgnoreCase) ||
                           (!Freemail.Contains(shownOrg) && (own.Any(o => OrgOf(DomainOf(o)) == shownOrg) || BrandDomains.Contains(shownOrg) ||
                                                             _knownDomains().Any(d => OrgOf(d) == shownOrg)));
            found.Add(new(borrowed ? CheckLevel.Danger : CheckLevel.Warning, $"The sender's name shows {shown.Value}, but the real address is {fromAddr}."));
        }

        // 4. Look-alike domains (paypa1.com, rnicrosoft.com, your-company.eu vs yourcompany.eu).
        if (fromDomain.Length > 0 && LookAlike(fromDomain, own) is { } like)
            found.Add(new(CheckLevel.Danger, $"{fromDomain} looks like {like}, but it's a different domain."));
        else if (fromDomain.Split('.').Any(l => l.StartsWith("xn--", StringComparison.Ordinal)))
            found.Add(new(CheckLevel.Warning, $"The sender's domain uses international characters ({Unicode(fromDomain)}), which can imitate other domains."));

        // 5. A well-known brand name on an address that isn't theirs (from a domain you've not had mail from before;
        //    brands legitimately send through partners you'll have seen, like delivery firms).
        if (from?.Name is { Length: > 0 } n2 && BrandIn(n2) is { } brand && !knownSender &&
            !brand.Tokens.Any(t => fromDomain.Contains(t, StringComparison.OrdinalIgnoreCase)))
            found.Add(new(CheckLevel.Warning, $"The sender calls themselves {brand.Name}, but the address {fromAddr} isn't one of {brand.Name}'s."));

        // 6. Replies diverted to a webmail address (not one of yours, e.g. calendar notifications), from a sender
        //    you haven't heard from before: small businesses you deal with often run on Gmail.
        var replyTo = m.ReplyTo.Mailboxes.FirstOrDefault()?.Address;
        if (!string.IsNullOrEmpty(replyTo) && !own.Contains(replyTo, StringComparer.OrdinalIgnoreCase) && !knownSender)
        {
            var rd = DomainOf(replyTo);
            if (!SameOrg(rd, fromDomain) && Freemail.Contains(OrgOf(rd)) && !Freemail.Contains(fromOrg))
                found.Add(new(CheckLevel.Warning, $"Replies go to {replyTo} (a free webmail address), not to {fromAddr}."));
        }

        // 7. Attachments that run code or open fake sign-in pages. Web pages and Office macros from a verified
        //    sender you know (a shop's receipt, your own mail) are normal; programs always get a mention.
        //    Your own mail with no server checks at all is a copy you sent (archived Sent mail).
        var trustedSender = fromSelf ? authentic || !auth.Present : authentic && knownSender && !Freemail.Contains(fromOrg);
        foreach (var file in m.Attachments.Select(a => a is MimePart p ? p.FileName : (a as MessagePart)?.ContentDisposition?.FileName)
                                          .Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f!.Trim()).Distinct())
        {
            // ATT00001.htm: the leftover body part Outlook and Apple Mail attach when forwarding.
            if (Regex.IsMatch(file, @"^ATT\d+\.html?$", RegexOptions.IgnoreCase)) continue;
            var ext = Path.GetExtension(file).ToLowerInvariant();
            var inner = Path.GetExtension(Path.GetFileNameWithoutExtension(file)).ToLowerInvariant();
            if (Runs.Contains(ext) && inner is ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".jpg" or ".png" or ".txt")
                found.Add(new(CheckLevel.Danger, $"The attachment {file} is a program disguised as a {inner.TrimStart('.')} file."));
            else if (Runs.Contains(ext))
                found.Add(new(CheckLevel.Warning, $"The attachment {file} is a program or script. Don't open it unless you were expecting it."));
            else if (trustedSender) continue;
            else if (WebPages.Contains(ext))
                found.Add(new(CheckLevel.Warning, $"The attachment {file} is a web page. Attached web pages are often fake sign-in forms."));
            else if (Macros.Contains(ext))
                found.Add(new(CheckLevel.Warning, $"The attachment {file} is an Office file with macros (programs inside)."));
            else if (DiskImages.Contains(ext))
                found.Add(new(CheckLevel.Warning, $"The attachment {file} is a disk image, a common way to slip malware past checks."));
        }

        return found.DistinctBy(f => f.Text).OrderByDescending(f => f.Level).ToList();
    }

    // ------------------------------------------------------------ look-alikes

    private string? LookAlike(string fromDomain, IReadOnlyCollection<string> own)
    {
        var org = OrgOf(fromDomain);
        var known = new HashSet<string>(_knownDomains().Select(OrgOf), StringComparer.OrdinalIgnoreCase);
        foreach (var d in own.Select(DomainOf).Where(d => d.Length > 0)) known.Add(OrgOf(d));
        foreach (var d in BrandDomains) known.Add(d);
        if (known.Contains(org)) return null;

        var label = Label(org);
        if (label.Length < 4) return null;
        var skeleton = Skeleton(label);
        foreach (var k in known)
        {
            var kl = Label(k);
            if (kl.Length < 4 || kl == label) continue; // same name, other country (ebay.ie / ebay.de) is fine
            if (Skeleton(kl) == skeleton) return k;
            if (kl.Length >= 6 && label.Length >= 6 && Math.Abs(kl.Length - label.Length) <= 1 && Distance(kl, label) == 1) return k;
            // brand-name domains with words added: paypal-security.com, microsoft-support.net
            if (BrandDomains.Contains(k) && kl.Length >= 5 && (label.StartsWith(kl + "-", StringComparison.Ordinal) || label.EndsWith("-" + kl, StringComparison.Ordinal)))
                return k;
        }
        return null;
    }

    /// <summary>The name part of an organisation's domain: "paypal" for paypal.co.uk.</summary>
    private static string Label(string org) => org.Split('.')[0];

    /// <summary>Collapses characters that look alike, so paypa1 and paypal compare equal.</summary>
    private static string Skeleton(string s)
    {
        s = s.ToLowerInvariant().Replace("rn", "m").Replace("vv", "w").Replace("cl", "d");
        var chars = s.Select(c => c switch { '0' => 'o', '1' or 'i' or '|' => 'l', '5' => 's', '3' => 'e', '4' => 'a', 'q' => 'g', _ => c })
                     .Where(c => c != '-');
        return new string(chars.ToArray());
    }

    private static int Distance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    private static string Unicode(string domain)
    {
        try { return new IdnMapping().GetUnicode(domain); } catch (ArgumentException) { return domain; }
    }

    // ----------------------------------------------------------------- brands

    private sealed record Brand(string Name, string[] Tokens);

    /// <summary>Brands most often impersonated, and the words their real sending domains contain.</summary>
    private static readonly Brand[] Brands =
    [
        new("PayPal", ["paypal"]),
        new("Microsoft", ["microsoft", "office", "outlook", "live.com", "xbox", "skype", "azure", "bing", "msn", "sharepoint", "onedrive"]),
        new("Office 365", ["microsoft", "office"]),
        new("Outlook", ["microsoft", "outlook"]),
        new("OneDrive", ["microsoft", "onedrive", "live.com"]),
        new("Apple", ["apple", "icloud", "itunes"]),
        new("iCloud", ["apple", "icloud"]),
        new("Amazon", ["amazon", "aws"]),
        new("Netflix", ["netflix"]),
        new("Google", ["google", "youtube", "gmail", "fitbit", "nest.com"]),
        new("Gmail", ["google", "gmail"]),
        new("DHL", ["dhl"]),
        new("FedEx", ["fedex"]),
        new("UPS", ["ups.com"]),
        new("DocuSign", ["docusign"]),
        new("Dropbox", ["dropbox"]),
        new("Facebook", ["facebook", "meta", "fb.com"]),
        new("Instagram", ["instagram", "facebookmail", "meta"]),
        new("WhatsApp", ["whatsapp", "facebookmail", "meta"]),
        new("LinkedIn", ["linkedin"]),
        new("Revolut", ["revolut"]),
        new("Coinbase", ["coinbase"]),
        new("Binance", ["binance"]),
        new("Norton", ["norton", "gen.com", "nortonlifelock"]),
        new("McAfee", ["mcafee"]),
        new("eBay", ["ebay"]),
        new("Steam", ["steampowered", "steamcommunity", "valvesoftware"]),
        new("Spotify", ["spotify"]),
    ];

    private static readonly string[] BrandDomains =
    [
        "paypal.com", "microsoft.com", "office.com", "outlook.com", "apple.com", "icloud.com", "amazon.com", "netflix.com",
        "google.com", "gmail.com", "dhl.com", "fedex.com", "docusign.com", "dropbox.com", "facebook.com", "instagram.com",
        "whatsapp.com", "linkedin.com", "revolut.com", "coinbase.com", "binance.com", "ebay.com", "steampowered.com", "spotify.com",
    ];

    /// <summary>A brand the display name starts with ("PayPal Service", "Microsoft account team").</summary>
    private static Brand? BrandIn(string displayName)
    {
        var name = Regex.Replace(displayName, @"[^\p{L}\p{N} ]", " ").Trim();
        return Brands.FirstOrDefault(b => name.Equals(b.Name, StringComparison.OrdinalIgnoreCase) ||
                                          name.StartsWith(b.Name + " ", StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------- reading AR

    /// <summary>
    /// Reads the top-most Authentication-Results header: the one added by your own receiving server.
    /// Lower ones travel with the message and can be forged by the sender, so they are ignored.
    /// </summary>
    public static AuthResults ReadAuth(MimeMessage m)
    {
        var header = m.Headers.FirstOrDefault(h => h.Field.Equals("Authentication-Results", StringComparison.OrdinalIgnoreCase));
        string? spf = null;
        var clauses = new List<AuthClause>();
        string? checkedBy = null;
        if (header is not null)
        {
            var value = Regex.Replace(header.Value, @"\s+", " ");
            var parts = SplitClauses(value);
            checkedBy = parts.Count > 0 ? parts[0].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() : null;
            foreach (var part in parts.Skip(1))
            {
                var mm = Regex.Match(part, @"^\s*([a-z\-]+)\s*=\s*([a-z]+)", RegexOptions.IgnoreCase);
                if (!mm.Success) continue;
                var method = mm.Groups[1].Value.ToLowerInvariant();
                var domain = Regex.Match(part, @"header\.(?:d|i)\s*=\s*@?""?([^\s;""]+)", RegexOptions.IgnoreCase) is { Success: true } d ? d.Groups[1].Value
                           : Regex.Match(part, @"(?:smtp\.mailfrom|header\.from)\s*=\s*""?([^\s;""]+)", RegexOptions.IgnoreCase) is { Success: true } f ? DomainOf(f.Groups[1].Value)
                           : null;
                clauses.Add(new AuthClause(method, mm.Groups[2].Value.ToLowerInvariant(), domain?.ToLowerInvariant(), part.Trim()));
            }
            spf = clauses.FirstOrDefault(c => c.Method == "spf")?.Result;
        }
        if (spf is null && m.Headers.FirstOrDefault(h => h.Field.Equals("Received-SPF", StringComparison.OrdinalIgnoreCase)) is { } rs)
        {
            var first = rs.Value.Trim().Split(' ', 2)[0].ToLowerInvariant();
            if (first.Length > 0) spf = first;
        }
        return new AuthResults
        {
            CheckedBy = checkedBy,
            Clauses = clauses,
            Spf = spf,
            Dmarc = clauses.FirstOrDefault(c => c.Method == "dmarc")?.Result,
            DmarcPolicy = PolicyOf(clauses.FirstOrDefault(c => c.Method == "dmarc")?.Raw),
        };
    }

    /// <summary>
    /// "p=reject" (most servers) or "policy=reject" (rspamd). A policy the receiving server made up because
    /// the domain publishes none (some providers mark this pSrc=config) doesn't count.
    /// </summary>
    private static string? PolicyOf(string? dmarcClause)
    {
        if (dmarcClause is null || Regex.IsMatch(dmarcClause, @"\bpSrc\s*=\s*config", RegexOptions.IgnoreCase)) return null;
        var m = Regex.Match(dmarcClause, @"\b(?:p|policy)\s*=\s*(none|quarantine|reject)\b", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    /// <summary>Splits on ';' outside parentheses and quotes (comments can contain ';').</summary>
    private static List<string> SplitClauses(string value)
    {
        var parts = new List<string>();
        int depth = 0, start = 0;
        var quoted = false;
        for (int i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '"') quoted = !quoted;
            else if (!quoted && c == '(') depth++;
            else if (!quoted && c == ')' && depth > 0) depth--;
            else if (!quoted && depth == 0 && c == ';')
            {
                parts.Add(value[start..i]);
                start = i + 1;
            }
        }
        parts.Add(value[start..]);
        return parts.Where(p => p.Trim().Length > 0).ToList();
    }

    // -------------------------------------------------------------- domains

    public static string DomainOf(string? address)
    {
        if (string.IsNullOrEmpty(address)) return "";
        var at = address.LastIndexOf('@');
        return (at >= 0 ? address[(at + 1)..] : address).Trim().Trim('<', '>', '"', '.').ToLowerInvariant();
    }

    /// <summary>The registrable domain: mail.ebay.co.uk → ebay.co.uk.</summary>
    public static string OrgOf(string domain)
    {
        var parts = domain.ToLowerInvariant().Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 2) return string.Join('.', parts);
        if (parts[^2] is "co" or "com" or "org" or "net" or "gov" or "ac" or "edu" or "ltd" or "plc" or "ne" or "or" && parts[^1].Length == 2)
            return string.Join('.', parts[^3..]);
        return string.Join('.', parts[^2..]);
    }

    /// <summary>Gmail, Outlook, Yahoo…: a domain shared by unrelated people.</summary>
    public static bool IsFreemail(string domain) => Freemail.Contains(domain);

    /// <summary>mail.ebay.ie and ebay.ie count as the same organisation.</summary>
    public static bool SameOrg(string a, string b) => a.Length == 0 || b.Length == 0 || OrgOf(a) == OrgOf(b);

    private static readonly Regex AddressIn = new(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.Compiled);

    private static readonly HashSet<string> Freemail = new(StringComparer.OrdinalIgnoreCase)
    {
        "gmail.com", "googlemail.com", "outlook.com", "hotmail.com", "hotmail.co.uk", "live.com", "live.ie", "msn.com",
        "yahoo.com", "yahoo.co.uk", "yahoo.ie", "ymail.com", "aol.com", "icloud.com", "me.com", "mac.com",
        "proton.me", "protonmail.com", "pm.me", "gmx.com", "gmx.net", "gmx.de", "mail.com", "yandex.com", "yandex.ru",
        "zoho.com", "tutanota.com", "tuta.io", "tuta.com", "tutamail.com", "qq.com", "163.com", "web.de", "mail.ru",
    };

    /// <summary>Forwarding/alias services that put the original sender's address in the name.</summary>
    private static readonly HashSet<string> Relays = new(StringComparer.OrdinalIgnoreCase)
    {
        "mozmail.com", "privaterelay.appleid.com", "appleid.com", "duck.com", "simplelogin.com", "simplelogin.co", "slmail.me",
        "anonaddy.com", "anonaddy.me", "addy.io", "33mail.com", "fastmail.com", "googlegroups.com", "groups.io",
    };

    private static readonly HashSet<string> Runs =new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".scr", ".bat", ".cmd", ".com", ".pif", ".js", ".jse", ".vbs", ".vbe", ".wsf", ".wsh", ".hta", ".ps1",
        ".msi", ".msix", ".appx", ".lnk", ".jar", ".cpl", ".reg", ".url", ".application",
    };
    private static readonly HashSet<string> WebPages = new(StringComparer.OrdinalIgnoreCase) { ".html", ".htm", ".shtml", ".xhtml", ".svg", ".mht", ".mhtml" };
    private static readonly HashSet<string> Macros = new(StringComparer.OrdinalIgnoreCase) { ".docm", ".xlsm", ".pptm", ".dotm", ".xltm", ".xlam" };
    private static readonly HashSet<string> DiskImages = new(StringComparer.OrdinalIgnoreCase) { ".iso", ".img", ".vhd", ".vhdx" };
}
