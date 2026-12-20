using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;

namespace Saddlebag.Core.Contacts;

public sealed record AddressBookInfo(string Href, string Name, string? CTag);
public sealed record CardInfo(string Href, string ETag);
public sealed record CardData(string Href, string ETag, string Card);

public sealed class CardDavException(string message) : Exception(message);

/// <summary>
/// Just enough CardDAV (RFC 6352) to keep an address book in step: find the books, list cards with
/// their versions (ETags), fetch cards, and put/delete them only if nobody changed them in between.
/// </summary>
public sealed class CardDavClient : IDisposable
{
    private static readonly XNamespace D = "DAV:";
    private static readonly XNamespace C = "urn:ietf:params:xml:ns:carddav";
    private static readonly XNamespace CS = "http://calendarserver.org/ns/";

    private readonly HttpClient _http;
    private readonly Uri _server;

    /// <param name="server">e.g. https://mail.example.com:8444/SOGo/dav/ (anything on the server works for discovery)</param>
    /// <param name="connectTo">Optional address to connect to instead of what the name resolves to (the server on the
    /// local network when the public name doesn't loop back). The certificate is still checked against the name.</param>
    public CardDavClient(Uri server, string user, string password, string? connectTo = null)
    {
        _server = server;
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
        if (!string.IsNullOrWhiteSpace(connectTo))
        {
            var host = connectTo.Trim();
            handler.ConnectCallback = async (ctx, ct) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(host, ctx.DnsEndPoint.Port, ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            };
        }
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}")));
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Saddlebag");
    }

    public void Dispose() => _http.Dispose();

    // ------------------------------------------------------------ discovery

    /// <summary>The address books of the signed-in user.</summary>
    public async Task<List<AddressBookInfo>> FindAddressBooksAsync(CancellationToken ct)
    {
        var principal = await FindPrincipalAsync(ct);
        var homeDoc = await PropfindAsync(principal, "0", Props(C + "addressbook-home-set"), ct);
        var home = homeDoc.Descendants(C + "addressbook-home-set").Elements(D + "href").Select(e => e.Value).FirstOrDefault()
                   ?? throw new CardDavException("The server didn't say where the address books are.");
        var doc = await PropfindAsync(new Uri(_server, home), "1", Props(D + "displayname", D + "resourcetype", CS + "getctag"), ct);
        return doc.Descendants(D + "response")
            .Where(r => r.Descendants(D + "resourcetype").Elements(C + "addressbook").Any())
            .Select(r => new AddressBookInfo(
                r.Element(D + "href")!.Value,
                r.Descendants(D + "displayname").FirstOrDefault()?.Value is { Length: > 0 } n ? n : r.Element(D + "href")!.Value.TrimEnd('/').Split('/')[^1],
                r.Descendants(CS + "getctag").FirstOrDefault()?.Value))
            .ToList();
    }

    private async Task<Uri> FindPrincipalAsync(CancellationToken ct)
    {
        foreach (var start in new[] { _server, new Uri(_server, "/.well-known/carddav") })
        {
            var uri = start;
            for (var hop = 0; hop < 4; hop++)
            {
                using var req = Request("PROPFIND", uri, "0", Props(D + "current-user-principal"));
                using var res = await _http.SendAsync(req, ct);
                if ((int)res.StatusCode is 301 or 302 or 307 or 308 && res.Headers.Location is { } loc) { uri = new Uri(uri, loc); continue; }
                if (res.StatusCode == HttpStatusCode.Unauthorized) throw new CardDavException("The contacts server didn't accept the user name or password.");
                if ((int)res.StatusCode != 207) break;
                var doc = XDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                var href = doc.Descendants(D + "current-user-principal").Elements(D + "href").Select(e => e.Value).FirstOrDefault();
                if (href is not null) return new Uri(uri, href);
                break;
            }
        }
        throw new CardDavException("Couldn't find the address books on the server (no CardDAV principal).");
    }

    // ------------------------------------------------------------ cards

    /// <summary>Every card in the book with its version.</summary>
    public async Task<List<CardInfo>> ListAsync(string bookHref, CancellationToken ct)
    {
        var doc = await PropfindAsync(new Uri(_server, bookHref), "1", Props(D + "getetag", D + "resourcetype"), ct);
        var book = new Uri(_server, bookHref).AbsolutePath.TrimEnd('/');
        return doc.Descendants(D + "response")
            .Where(r => !r.Descendants(D + "resourcetype").Elements(D + "collection").Any())
            .Select(r => (Href: r.Element(D + "href")!.Value, ETag: r.Descendants(D + "getetag").FirstOrDefault()?.Value ?? ""))
            .Where(x => new Uri(_server, x.Href).AbsolutePath.TrimEnd('/') != book)
            .Select(x => new CardInfo(x.Href, x.ETag))
            .ToList();
    }

    /// <summary>The cards themselves, fetched in batches.</summary>
    public async Task<List<CardData>> GetAsync(string bookHref, IReadOnlyList<string> hrefs, CancellationToken ct)
    {
        var list = new List<CardData>();
        foreach (var chunk in hrefs.Chunk(100))
        {
            var body = new XDocument(new XElement(C + "addressbook-multiget",
                new XAttribute(XNamespace.Xmlns + "d", D), new XAttribute(XNamespace.Xmlns + "c", C),
                new XElement(D + "prop", new XElement(D + "getetag"), new XElement(C + "address-data")),
                chunk.Select(h => new XElement(D + "href", h))));
            using var req = Request("REPORT", new Uri(_server, bookHref), "1", body);
            using var res = await _http.SendAsync(req, ct);
            if ((int)res.StatusCode != 207) throw new CardDavException($"The server refused to send the cards ({(int)res.StatusCode} {res.ReasonPhrase}).");
            var doc = XDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            foreach (var r in doc.Descendants(D + "response"))
            {
                var data = r.Descendants(C + "address-data").FirstOrDefault()?.Value;
                if (data is null) continue;
                list.Add(new CardData(r.Element(D + "href")!.Value, r.Descendants(D + "getetag").FirstOrDefault()?.Value ?? "", data));
            }
        }
        return list;
    }

    /// <summary>
    /// Stores a card. <paramref name="ifMatch"/> = the version you last saw (update), or null to create
    /// (fails if something is already there). Returns the new version, or null when the server
    /// didn't say (then list the book to learn it). Throws <see cref="CardDavConflictException"/> when it changed meanwhile.
    /// </summary>
    public async Task<string?> PutAsync(string href, string card, string? ifMatch, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, new Uri(_server, href))
        {
            Content = new StringContent(card, new UTF8Encoding(false), "text/vcard"),
        };
        if (ifMatch is { Length: > 0 }) req.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        else req.Headers.TryAddWithoutValidation("If-None-Match", "*");
        HttpResponseMessage res;
        try { res = await _http.SendAsync(req, ct); }
        catch (HttpRequestException ex) when (!ct.IsCancellationRequested)
        {
            // The connection dropped. Try once more; if the first try got through, "already there" means done.
            await Task.Delay(500, ct);
            using var again = new HttpRequestMessage(HttpMethod.Put, new Uri(_server, href))
            {
                Content = new StringContent(card, new UTF8Encoding(false), "text/vcard"),
            };
            if (ifMatch is { Length: > 0 }) again.Headers.TryAddWithoutValidation("If-Match", ifMatch);
            else again.Headers.TryAddWithoutValidation("If-None-Match", "*");
            try { res = await _http.SendAsync(again, ct); }
            catch (HttpRequestException ex2) { throw new CardDavException($"Couldn't send {href}: {ex2.InnerException?.Message ?? ex2.Message} (first try: {ex.InnerException?.Message ?? ex.Message})"); }
            if (res.StatusCode == HttpStatusCode.PreconditionFailed && ifMatch is null) { res.Dispose(); return null; }
        }
        using var _ = res;
        if (res.StatusCode == HttpStatusCode.PreconditionFailed) throw new CardDavConflictException(href);
        if (!res.IsSuccessStatusCode)
            throw new CardDavException($"The server refused to store a card ({(int)res.StatusCode} {res.ReasonPhrase}): {Short(await res.Content.ReadAsStringAsync(ct))}");
        return res.Headers.ETag?.ToString();
    }

    public async Task DeleteAsync(string href, string? ifMatch, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, new Uri(_server, href));
        if (ifMatch is { Length: > 0 }) req.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        using var res = await _http.SendAsync(req, ct);
        if (res.StatusCode == HttpStatusCode.PreconditionFailed) throw new CardDavConflictException(href);
        if (!res.IsSuccessStatusCode && res.StatusCode != HttpStatusCode.NotFound)
            throw new CardDavException($"The server refused to delete a card ({(int)res.StatusCode} {res.ReasonPhrase}).");
    }

    // ------------------------------------------------------------ plumbing

    private static XDocument Props(params XName[] names) =>
        new(new XElement(D + "propfind", new XAttribute(XNamespace.Xmlns + "d", D), new XAttribute(XNamespace.Xmlns + "c", C),
            new XAttribute(XNamespace.Xmlns + "cs", CS), new XElement(D + "prop", names.Select(n => new XElement(n)))));

    private static HttpRequestMessage Request(string method, Uri uri, string depth, XDocument body)
    {
        var req = new HttpRequestMessage(new HttpMethod(method), uri)
        {
            Content = new StringContent(body.Declaration + body.ToString(SaveOptions.DisableFormatting), new UTF8Encoding(false), "application/xml"),
        };
        req.Headers.TryAddWithoutValidation("Depth", depth);
        return req;
    }

    private async Task<XDocument> PropfindAsync(Uri uri, string depth, XDocument body, CancellationToken ct)
    {
        using var req = Request("PROPFIND", uri, depth, body);
        using var res = await _http.SendAsync(req, ct);
        if (res.StatusCode == HttpStatusCode.Unauthorized) throw new CardDavException("The contacts server didn't accept the user name or password.");
        if ((int)res.StatusCode != 207) throw new CardDavException($"The contacts server answered {(int)res.StatusCode} {res.ReasonPhrase} for {uri.AbsolutePath}.");
        return XDocument.Parse(await res.Content.ReadAsStringAsync(ct));
    }

    private static string Short(string s) => s.Length > 200 ? s[..200] + "…" : s;
}

public sealed class CardDavConflictException(string href) : Exception($"The card changed on the server meanwhile: {href}")
{
    public string Href { get; } = href;
}
