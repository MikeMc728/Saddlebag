using MimeKit;

namespace Saddlebag.Core.Rendering;

/// <summary>Who a reply goes to.</summary>
public static class ReplyAddressing
{
    /// <summary>
    /// To: the Reply-To (or sender). When the message was sent by the replying account itself (its own sent mail), the
    /// reply goes to the original recipients instead. Mail from one of your *other* accounts is an ordinary message
    /// and is answered to its sender. Reply all adds the other recipients as Cc, leaving out every address of yours.
    /// </summary>
    public static (List<MailboxAddress> To, List<MailboxAddress> Cc) For(
        MimeMessage original, IEnumerable<string> accountAddresses, IEnumerable<string> allMyAddresses, bool replyAll)
    {
        var self = accountAddresses.Select(a => a.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var mine = allMyAddresses.Select(a => a.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var to = original.ReplyTo.Mailboxes.Any() ? original.ReplyTo.Mailboxes.ToList() : original.From.Mailboxes.ToList();
        var ownSent = original.From.Mailboxes.Any() && original.From.Mailboxes.All(m => self.Contains(m.Address));
        if (ownSent && original.To.Mailboxes.Any()) to = original.To.Mailboxes.ToList();

        var cc = new List<MailboxAddress>();
        if (replyAll)
        {
            var already = to.Select(m => m.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
            cc = original.To.Mailboxes.Concat(original.Cc.Mailboxes)
                .Where(m => !mine.Contains(m.Address) && already.Add(m.Address)).ToList();
        }
        return (to, cc);
    }
}
