using System.Net.Sockets;
using MailKit.Net.Imap;
using Saddlebag.Core.Security;
using Saddlebag.Core.Sync;

namespace Saddlebag.Core.Tests;

public class SyncResilienceTests
{
    [Fact]
    public void A_dropped_connection_counts_as_temporary()
    {
        // What a line drop actually looks like in the log: an IOException wrapping a socket reset.
        var reset = new IOException("An existing connection was forcibly closed by the remote host.",
            new SocketException((int)SocketError.ConnectionReset));
        Assert.True(NetworkErrors.IsTransient(reset));
        Assert.True(NetworkErrors.IsTransient(new SocketException((int)SocketError.HostUnreachable)));
        Assert.True(NetworkErrors.IsTransient(new HttpRequestException("An error occurred while sending the request.")));
        Assert.True(NetworkErrors.IsTransient(new TimeoutException()));
        Assert.True(NetworkErrors.IsTransient(new ImapProtocolException("The IMAP server has unexpectedly disconnected.")));
    }

    [Fact]
    public void Real_problems_are_not_hidden_as_reconnecting()
    {
        Assert.False(NetworkErrors.IsTransient(new MailKit.Security.AuthenticationException("Authentication failed.")));
        Assert.False(NetworkErrors.IsTransient(new MissingPasswordException("No password saved")));
        Assert.False(NetworkErrors.IsTransient(new SignInRequiredException("Sign in with Microsoft")));
        Assert.False(NetworkErrors.IsTransient(new InvalidOperationException("bug")));
        Assert.False(NetworkErrors.IsTransient(new IOException("Disk full")));
        // A bad certificate during the TLS handshake stays a real error even though sockets are involved.
        Assert.False(NetworkErrors.IsTransient(new System.Security.Authentication.AuthenticationException("certificate",
            new SocketException((int)SocketError.ConnectionReset))));
    }

    [Theory]
    [InlineData(1_000_000, 15_728_640, false, false, "")]          // ~1 GB of Gmail's 15 GB
    [InlineData(14_300_000, 15_728_640, true, false, "Mailbox 90% full")]
    [InlineData(15_500_000, 15_728_640, true, true, "Mailbox full (98%)")]
    [InlineData(20_000_000, 15_728_640, true, true, "Mailbox full (100%)")] // over quota
    public void Mailbox_warnings_start_at_90_percent(long usedKb, long limitKb, bool warn, bool full, string line)
    {
        var q = MailboxQuota.FromKilobytes(usedKb, limitKb)!;
        Assert.Equal(warn, q.IsWarning);
        Assert.Equal(full, q.IsFull);
        Assert.Equal(line, q.Warning);
    }

    [Fact]
    public void No_limit_means_no_quota()
    {
        Assert.Null(MailboxQuota.FromKilobytes(500, 0));
        Assert.Null(MailboxQuota.FromKilobytes(500, null));
        Assert.Null(MailboxQuota.FromKilobytes(null, 1000));
    }

    [Fact]
    public void Sizes_read_naturally()
    {
        var q = MailboxQuota.FromKilobytes(3_355_443, 15_728_640)!; // 3.2 GB of 15 GB
        Assert.Equal("3.2 GB of 15 GB used (21%)", q.Describe());
        Assert.Equal("512 MB", MailboxQuota.Size(512L << 20));
    }
}
