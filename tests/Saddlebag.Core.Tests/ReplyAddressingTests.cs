using MimeKit;
using Saddlebag.Core.Rendering;

namespace Saddlebag.Core.Tests;

public class ReplyAddressingTests
{
    private static MimeMessage Msg(string from, string to, string? cc = null, string? replyTo = null)
    {
        var m = new MimeMessage { Subject = "test" };
        m.From.AddRange(InternetAddressList.Parse(from));
        m.To.AddRange(InternetAddressList.Parse(to));
        if (cc is not null) m.Cc.AddRange(InternetAddressList.Parse(cc));
        if (replyTo is not null) m.ReplyTo.AddRange(InternetAddressList.Parse(replyTo));
        return m;
    }

    private static string[] Addr(IEnumerable<MailboxAddress> list) => list.Select(m => m.Address).ToArray();

    private static readonly string[] Mine = ["first@example.com", "second@example.com", "alias@example.com"];

    [Fact]
    public void Mail_from_your_other_account_is_answered_to_its_sender()
    {
        // Sent from one of your accounts to another, answered in the receiving account: back to the sender, not to yourself.
        var (to, _) = ReplyAddressing.For(Msg("Me <second@example.com>", "first@example.com"), ["first@example.com"], Mine, replyAll: false);
        Assert.Equal(["second@example.com"], Addr(to));
    }

    [Fact]
    public void Replying_to_your_own_sent_mail_goes_to_its_recipients()
    {
        var (to, _) = ReplyAddressing.For(Msg("first@example.com", "Bob <bob@other.com>"), ["first@example.com"], Mine, replyAll: false);
        Assert.Equal(["bob@other.com"], Addr(to));
    }

    [Fact]
    public void An_alias_of_the_account_counts_as_its_own_sent_mail()
    {
        var (to, _) = ReplyAddressing.For(Msg("alias@example.com", "bob@other.com"), ["first@example.com", "alias@example.com"], Mine, replyAll: false);
        Assert.Equal(["bob@other.com"], Addr(to));
    }

    [Fact]
    public void Reply_To_header_wins_over_From()
    {
        var (to, _) = ReplyAddressing.For(Msg("news@shop.com", "first@example.com", replyTo: "help@shop.com"), ["first@example.com"], Mine, replyAll: false);
        Assert.Equal(["help@shop.com"], Addr(to));
    }

    [Fact]
    public void Reply_all_copies_everyone_else_but_none_of_your_addresses()
    {
        var m = Msg("alice@other.com", "first@example.com, bob@other.com, second@example.com", cc: "carol@other.com, alice@other.com");
        var (to, cc) = ReplyAddressing.For(m, ["first@example.com"], Mine, replyAll: true);
        Assert.Equal(["alice@other.com"], Addr(to));
        Assert.Equal(["bob@other.com", "carol@other.com"], Addr(cc));
    }

    [Fact]
    public void Plain_reply_has_no_cc()
    {
        var (_, cc) = ReplyAddressing.For(Msg("alice@other.com", "first@example.com, bob@other.com"), ["first@example.com"], Mine, replyAll: false);
        Assert.Empty(cc);
    }
}
