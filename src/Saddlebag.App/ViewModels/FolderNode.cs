using System.Collections.ObjectModel;
using Saddlebag.Core.Storage;

namespace Saddlebag.ViewModels;

public enum FolderNodeKind { Unified, Account, Folder, SavedSearches, Search }

public sealed class FolderNode : Observable
{
    private int _unread;
    private bool _isExpanded;
    private bool _isSelected;
    private string _status = "";
    private bool _statusIsError;

    public required FolderNodeKind Kind { get; init; }
    public required string Name { get; init; }
    public string? AccountId { get; init; }
    public long? FolderId { get; init; }
    public string? Path { get; init; }
    public string? Role { get; init; }
    /// <summary>Saved search: what it searches for.</summary>
    public string? Query { get; init; }
    public bool Selectable { get; init; } = true;
    public ObservableCollection<FolderNode> Children { get; } = new();

    public string Icon => Kind switch
    {
        FolderNodeKind.SavedSearches => "",
        FolderNodeKind.Search => "",
        FolderNodeKind.Unified => "",
        FolderNodeKind.Account => "",
        _ => Role switch
        {
            FolderRoles.Inbox => "",
            FolderRoles.Sent => "",
            FolderRoles.Drafts => "",
            FolderRoles.Trash => "",
            FolderRoles.Junk => "",
            FolderRoles.Archive => "",
            FolderRoles.All => "",
            FolderRoles.Flagged => "",
            _ => "",
        },
    };

    public int Unread
    {
        get => _unread;
        set { if (Set(ref _unread, value)) { Raise(nameof(UnreadText)); Raise(nameof(HasUnread)); } }
    }

    public string UnreadText => _unread > 0 ? _unread.ToString("N0") : "";
    public bool HasUnread => _unread > 0;

    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    private bool _isDropTarget;
    /// <summary>Something being dragged would land here if dropped now.</summary>
    public bool IsDropTarget { get => _isDropTarget; set => Set(ref _isDropTarget, value); }

    /// <summary>Sync status, shown on account nodes.</summary>
    public string Status { get => _status; set => Set(ref _status, value); }
    public bool StatusIsError { get => _statusIsError; set => Set(ref _statusIsError, value); }

    private string _quota = "", _quotaTip = "";
    private bool _quotaIsError;
    /// <summary>"Mailbox 92% full" on an account nearly out of space; "" otherwise.</summary>
    public string Quota { get => _quota; set => Set(ref _quota, value); }
    public bool QuotaIsError { get => _quotaIsError; set => Set(ref _quotaIsError, value); }
    public string QuotaTip { get => _quotaTip; set => Set(ref _quotaTip, value); }

    public override string ToString() => Name;

    public IEnumerable<FolderNode> SelfAndDescendants()
    {
        yield return this;
        foreach (var c in Children)
            foreach (var d in c.SelfAndDescendants())
                yield return d;
    }
}
