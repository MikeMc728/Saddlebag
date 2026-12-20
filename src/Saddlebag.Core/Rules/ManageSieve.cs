using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Saddlebag.Core.Rules;

public sealed class ManageSieveException(string message) : Exception(message);

/// <summary>
/// A small ManageSieve client (RFC 5804): enough to list, upload, check and activate scripts.
/// Always upgrades to TLS (STARTTLS) before logging in, and checks the certificate against
/// <c>tlsHost</c> (the mail server's name), so it can connect by LAN address safely.
/// </summary>
public sealed partial class ManageSieve : IAsyncDisposable
{
    private readonly TcpClient _tcp = new();
    private Stream _stream = null!;
    private StreamReader _reader = null!;

    public HashSet<string> Extensions { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string Implementation { get; private set; } = "";

    public static async Task<ManageSieve> ConnectAsync(string host, int port, string tlsHost, string user, string password, CancellationToken ct)
    {
        var s = new ManageSieve();
        try
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                await s._tcp.ConnectAsync(host, port, timeout.Token);
            }
            s.Attach(s._tcp.GetStream());
            var caps = await s.ReadResponseAsync(ct);
            if (!caps.Ok) throw new ManageSieveException("The server refused the connection: " + caps.Message);
            if (!caps.Lines.Any(l => l.StartsWith("\"STARTTLS\"", StringComparison.OrdinalIgnoreCase)))
                throw new ManageSieveException("The rules server doesn't offer encryption (STARTTLS), so Saddlebag won't send your password to it.");

            await s.SendAsync("STARTTLS", ct);
            var tls = await s.ReadResponseAsync(ct);
            if (!tls.Ok) throw new ManageSieveException("STARTTLS failed: " + tls.Message);
            var ssl = new SslStream(s._tcp.GetStream(), false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = tlsHost }, ct);
            s.Attach(ssl);
            s.ParseCapabilities((await s.ReadResponseAsync(ct)).Lines);

            var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"\0{user}\0{password}"));
            await s.SendAsync($"AUTHENTICATE \"PLAIN\" \"{auth}\"", ct);
            var login = await s.ReadResponseAsync(ct);
            if (!login.Ok) throw new ManageSieveException("The rules server didn't accept your password: " + login.Message);
            return s;
        }
        catch
        {
            await s.DisposeAsync();
            throw;
        }
    }

    private void Attach(Stream stream)
    {
        _stream = stream;
        _reader = new StreamReader(stream, new UTF8Encoding(false), false, 4096, leaveOpen: true);
    }

    private void ParseCapabilities(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var m = CapabilityLine().Match(line);
            if (!m.Success) continue;
            if (m.Groups[1].Value.Equals("SIEVE", StringComparison.OrdinalIgnoreCase))
                foreach (var ext in m.Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)) Extensions.Add(ext);
            else if (m.Groups[1].Value.Equals("IMPLEMENTATION", StringComparison.OrdinalIgnoreCase))
                Implementation = m.Groups[2].Value;
        }
    }

    public sealed record ScriptInfo(string Name, bool Active);

    public async Task<List<ScriptInfo>> ListScriptsAsync(CancellationToken ct)
    {
        await SendAsync("LISTSCRIPTS", ct);
        var r = await ReadResponseAsync(ct);
        if (!r.Ok) throw new ManageSieveException("Couldn't list scripts: " + r.Message);
        return r.Lines.Select(l => ScriptLine().Match(l)).Where(m => m.Success)
                .Select(m => new ScriptInfo(m.Groups[1].Value, m.Groups[2].Success)).ToList();
    }

    public async Task<string> GetScriptAsync(string name, CancellationToken ct)
    {
        await SendAsync($"GETSCRIPT {Quote(name)}", ct);
        var r = await ReadResponseAsync(ct);
        if (!r.Ok) throw new ManageSieveException($"Couldn't read script {name}: " + r.Message);
        return r.Literal ?? "";
    }

    /// <summary>Asks the server to compile the script without saving it. Returns null if fine, else the error.</summary>
    public async Task<string?> CheckScriptAsync(string script, CancellationToken ct)
    {
        await SendLiteralAsync("CHECKSCRIPT", null, script, ct);
        var r = await ReadResponseAsync(ct);
        return r.Ok ? null : r.Message;
    }

    public async Task PutScriptAsync(string name, string script, CancellationToken ct)
    {
        await SendLiteralAsync("PUTSCRIPT", name, script, ct);
        var r = await ReadResponseAsync(ct);
        if (!r.Ok) throw new ManageSieveException("The server rejected the rules: " + r.Message);
    }

    public async Task SetActiveAsync(string name, CancellationToken ct)
    {
        await SendAsync($"SETACTIVE {Quote(name)}", ct);
        var r = await ReadResponseAsync(ct);
        if (!r.Ok) throw new ManageSieveException("Couldn't switch the rules on: " + r.Message);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_stream is not null && _tcp.Connected)
            {
                await SendAsync("LOGOUT", CancellationToken.None);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await ReadResponseAsync(cts.Token);
            }
        }
        catch (Exception) { }
        _stream?.Dispose();
        _tcp.Dispose();
    }

    // -------------------------------------------------------------- protocol

    private sealed record Response(bool Ok, string Message, List<string> Lines, string? Literal);

    private async Task SendAsync(string command, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(command + "\r\n");
        await _stream.WriteAsync(bytes, ct);
        await _stream.FlushAsync(ct);
    }

    private async Task SendLiteralAsync(string command, string? name, string content, CancellationToken ct)
    {
        content = content.Replace("\r\n", "\n").Replace("\n", "\r\n");
        var body = Encoding.UTF8.GetBytes(content);
        var head = name is null ? $"{command} {{{body.Length}+}}\r\n" : $"{command} {Quote(name)} {{{body.Length}+}}\r\n";
        await _stream.WriteAsync(Encoding.UTF8.GetBytes(head), ct);
        await _stream.WriteAsync(body, ct);
        await _stream.WriteAsync("\r\n"u8.ToArray(), ct);
        await _stream.FlushAsync(ct);
    }

    /// <summary>Reads lines until OK / NO / BYE. A {n} literal (GETSCRIPT) is returned whole.</summary>
    private async Task<Response> ReadResponseAsync(CancellationToken ct)
    {
        var lines = new List<string>();
        string? literal = null;
        while (true)
        {
            var line = await _reader.ReadLineAsync(ct) ?? throw new ManageSieveException("The rules server closed the connection.");
            var lit = LiteralStart().Match(line);
            if (lit.Success)
            {
                var length = int.Parse(lit.Groups[1].Value);
                var buffer = new char[length];
                var read = 0;
                // Dovecot scripts are ASCII/UTF-8; reading chars is close enough for display and comparison.
                while (read < length)
                {
                    var n = await _reader.ReadAsync(buffer.AsMemory(read, length - read), ct);
                    if (n == 0) break;
                    read += n;
                }
                literal = new string(buffer, 0, read);
                continue;
            }
            if (line.StartsWith("OK", StringComparison.OrdinalIgnoreCase)) return new Response(true, MessageOf(line), lines, literal);
            if (line.StartsWith("NO", StringComparison.OrdinalIgnoreCase) || line.StartsWith("BYE", StringComparison.OrdinalIgnoreCase))
                return new Response(false, MessageOf(line), lines, literal);
            if (line.Length > 0) lines.Add(line);
        }
    }

    private static string MessageOf(string line)
    {
        var q = line.IndexOf('"');
        return q >= 0 ? line[(q + 1)..].TrimEnd('"') : line;
    }

    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    [GeneratedRegex("^\"([^\"]+)\"(?:\\s+\"([^\"]*)\")?")]
    private static partial Regex CapabilityLine();

    [GeneratedRegex("^\"((?:[^\"\\\\]|\\\\.)*)\"(\\s+ACTIVE)?", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptLine();

    [GeneratedRegex(@"^\{(\d+)\+?\}$")]
    private static partial Regex LiteralStart();
}
