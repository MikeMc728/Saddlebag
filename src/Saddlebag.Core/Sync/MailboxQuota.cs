namespace Saddlebag.Core.Sync;

/// <summary>How full an account's mailbox is, as the server reports it (IMAP QUOTA).</summary>
public sealed record MailboxQuota(long UsedBytes, long LimitBytes)
{
    /// <summary>From this point the account shows a warning.</summary>
    public const int WarnPercent = 90;
    /// <summary>From this point the warning is red: new mail may start bouncing.</summary>
    public const int FullPercent = 97;

    public int Percent => LimitBytes > 0 ? (int)Math.Min(100, UsedBytes * 100 / LimitBytes) : 0;
    public bool IsWarning => LimitBytes > 0 && Percent >= WarnPercent;
    public bool IsFull => LimitBytes > 0 && Percent >= FullPercent;

    /// <summary>Servers report kilobytes (1024 bytes); null or 0 means no limit.</summary>
    public static MailboxQuota? FromKilobytes(long? usedKb, long? limitKb) =>
        limitKb is > 0 && usedKb is >= 0 ? new MailboxQuota(usedKb.Value * 1024, limitKb.Value * 1024) : null;

    public string Describe() => $"{Size(UsedBytes)} of {Size(LimitBytes)} used ({Percent}%)";

    /// <summary>The short line under the account, or "" when there's nothing to warn about.</summary>
    public string Warning => IsFull ? $"Mailbox full ({Percent}%)" : IsWarning ? $"Mailbox {Percent}% full" : "";

    public static string Size(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.#} GB" : $"{Math.Max(1, bytes >> 20)} MB";
}
