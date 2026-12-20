namespace Saddlebag.Core.Storage;

public static class FolderRoles
{
    public const string Inbox = "inbox";
    public const string Sent = "sent";
    public const string Drafts = "drafts";
    public const string Trash = "trash";
    public const string Junk = "junk";
    public const string Archive = "archive";
    public const string All = "all";
    public const string Flagged = "flagged";
    public const string Important = "important";

    /// <summary>Sort order in the folder tree.</summary>
    public static int Rank(string? role) => role switch
    {
        Inbox => 0, Drafts => 1, Sent => 2, Archive => 3, Junk => 4, Trash => 5, All => 6, Flagged => 7, Important => 8,
        _ => 20,
    };
}

[Flags]
public enum MailFlags
{
    None = 0,
    Seen = 1,
    Answered = 2,
    Flagged = 4,
    Deleted = 8,
    Draft = 16,
}

public sealed class FolderInfo
{
    public long Id { get; init; }
    public string AccountId { get; init; } = "";
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Delimiter { get; init; }
    public string? Role { get; init; }
    public bool Selectable { get; init; } = true;
    public long UidValidity { get; init; }
    public ulong HighestModSeq { get; init; }
    public string? SyncState { get; init; }

    public string? ParentPath
    {
        get
        {
            if (string.IsNullOrEmpty(Delimiter)) return null;
            var i = Path.LastIndexOf(Delimiter, StringComparison.Ordinal);
            return i > 0 ? Path[..i] : null;
        }
    }
}

public sealed class MessageRow
{
    public long Id { get; init; }
    public long LocationId { get; init; }
    public long FolderId { get; init; }
    public string AccountId { get; init; } = "";
    public uint Uid { get; init; }
    public string? RemoteId { get; init; }
    public MailFlags Flags { get; set; }
    public string Subject { get; init; } = "";
    public string FromName { get; init; } = "";
    public string FromAddress { get; init; } = "";
    public string ToText { get; init; } = "";
    public string CcText { get; init; } = "";
    public DateTimeOffset Date { get; init; }
    public bool HasAttachments { get; init; }
    public string Preview { get; init; } = "";
    public string Blob { get; init; } = "";
    public string ThreadKey { get; init; } = "";
    public string? MessageId { get; init; }
    public string? FolderRole { get; init; }
    public long Size { get; init; }
    public string FolderName { get; init; } = "";
    /// <summary>A delivery report came back for this message: someone didn't get it.</summary>
    public bool Bounced { get; init; }
}

public sealed class Contact
{
    public long Id { get; set; }
    public string Book { get; set; } = "Personal";
    public string DisplayName { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Nickname { get; set; } = "";
    public List<string> Emails { get; set; } = new();
    public List<string> Phones { get; set; } = new();
    public string Organization { get; set; } = "";
    public string Notes { get; set; } = "";
    public string? SourceUid { get; set; }

    public string BestName =>
        !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName
        : $"{FirstName} {LastName}".Trim() is { Length: > 0 } n ? n
        : Emails.FirstOrDefault() ?? "(no name)";

    public string PrimaryEmail => Emails.FirstOrDefault() ?? "";
}

public sealed record AddressSuggestion(string Name, string Email, bool IsContact)
{
    public string Display => string.IsNullOrWhiteSpace(Name) ? Email : $"{Name} <{Email}>";
}
