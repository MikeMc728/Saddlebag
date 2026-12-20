using System.Text.RegularExpressions;
using Saddlebag.Core.Storage;

namespace Saddlebag.ViewModels;

/// <summary>
/// One row in the message list: a single message, or (with conversations on)
/// a whole thread represented by its newest message.
/// </summary>
public sealed partial class MessageItem : Observable
{
    private IReadOnlyList<MessageRow>? _thread;

    public MessageItem(MessageRow row, string? accountName = null, bool sentView = false)
    {
        Row = row;
        AccountName = accountName;
        SentView = sentView;
    }

    public MessageRow Row { get; private set; }
    public string? AccountName { get; }
    /// <summary>In Sent/Drafts the column header already says "To".</summary>
    public bool SentView { get; }

    /// <summary>All messages of the thread in this view, newest first (null when not grouped).</summary>
    public IReadOnlyList<MessageRow>? Thread
    {
        get => _thread;
        set { _thread = value; Raise(nameof(ThreadCountText)); RaiseFlags(); }
    }

    public IReadOnlyList<MessageRow> Rows => _thread ?? [Row];
    public long LocationId => Row.LocationId;
    /// <summary>Identity in the list: the thread when grouped, else the message's location.</summary>
    public string Key => _thread is null ? "m" + Row.LocationId : "t" + Row.ThreadKey + "|" + Row.FolderId;

    public string From => string.IsNullOrWhiteSpace(Row.FromName) ? Row.FromAddress : Row.FromName;
    private bool IsOutgoing => Row.FolderRole is FolderRoles.Sent or FolderRoles.Drafts;

    public string Correspondent
    {
        get
        {
            if (!IsOutgoing) return From;
            var to = string.IsNullOrWhiteSpace(Row.ToText) ? "(nobody)" : Row.ToText;
            return SentView ? to : "To: " + to;
        }
    }

    public string CorrespondentTip => IsOutgoing ? Row.ToText : $"{Row.FromName} <{Row.FromAddress}>".Trim();
    public string Subject => string.IsNullOrWhiteSpace(Row.Subject) ? "(no subject)" : Row.Subject;
    public string Preview => Row.Preview;
    public string ToText => Row.ToText;
    public string FolderName => Row.FolderRole == FolderRoles.Inbox ? "Inbox" : Row.FolderName;
    public string SizeText => Row.Size >= 1048576 ? $"{Row.Size / 1048576.0:N1} MB" : $"{Math.Max(1, Row.Size / 1024)} KB";

    /// <summary>Subject without Re:/Fwd: prefixes, for sorting.</summary>
    public string SortSubject => SubjectPrefix().Replace(Subject, "").Trim();

    public int ThreadCount => _thread?.Count ?? 1;
    public string ThreadCountText => ThreadCount > 1 ? $"({ThreadCount})" : "";

    public string DateText
    {
        get
        {
            var d = Row.Date;
            var now = DateTimeOffset.Now;
            if (d.Date == now.Date) return d.ToString("HH:mm");
            if (d > now.AddDays(-6)) return d.ToString("ddd HH:mm");
            if (d.Year == now.Year) return d.ToString("d MMM, HH:mm");
            return d.ToString("d MMM yyyy");
        }
    }

    public string FullDate => Row.Date.ToString("dddd d MMMM yyyy, HH:mm");

    public bool IsUnread => Rows.Any(r => !r.Flags.HasFlag(MailFlags.Seen));
    public bool IsFlagged => Rows.Any(r => r.Flags.HasFlag(MailFlags.Flagged));
    public bool IsAnswered => Row.Flags.HasFlag(MailFlags.Answered);
    public bool HasAttachments => Rows.Any(r => r.HasAttachments);
    /// <summary>A delivery report came back: someone didn't get it.</summary>
    public bool IsBounced => Rows.Any(r => r.Bounced);

    public void Update(MessageRow row, IReadOnlyList<MessageRow>? thread)
    {
        Row = row;
        _thread = thread;
        Raise(nameof(ThreadCountText));
        RaiseFlags();
    }

    public override string ToString() => $"{Correspondent} - {Subject}";

    public void RaiseFlags()
    {
        Raise(nameof(IsUnread));
        Raise(nameof(IsFlagged));
        Raise(nameof(IsAnswered));
        Raise(nameof(HasAttachments));
        Raise(nameof(IsBounced));
    }

    [GeneratedRegex(@"^\s*((re|fwd?|fw|aw|sv|antw)\s*(\[\d+\])?\s*:\s*)+", RegexOptions.IgnoreCase)]
    private static partial Regex SubjectPrefix();
}
