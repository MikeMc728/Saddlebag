using System.Windows.Input;

namespace Saddlebag.ViewModels;

public static class Commands
{
    public static readonly RoutedUICommand GetMail = new("Get mail", nameof(GetMail), typeof(Commands));
    public static readonly RoutedUICommand Write = new("Write", nameof(Write), typeof(Commands));
    public static readonly RoutedUICommand Reply = new("Reply", nameof(Reply), typeof(Commands));
    public static readonly RoutedUICommand ReplyAll = new("Reply all", nameof(ReplyAll), typeof(Commands));
    public static readonly RoutedUICommand Forward = new("Forward", nameof(Forward), typeof(Commands));
    public static readonly RoutedUICommand Delete = new("Delete", nameof(Delete), typeof(Commands));
    public static readonly RoutedUICommand ToggleRead = new("Mark read/unread", nameof(ToggleRead), typeof(Commands));
    public static readonly RoutedUICommand ToggleFlag = new("Flag", nameof(ToggleFlag), typeof(Commands));
    public static readonly RoutedUICommand Archive = new("Archive", nameof(Archive), typeof(Commands));
    public static readonly RoutedUICommand Print = new("Print", nameof(Print), typeof(Commands));
    public static readonly RoutedUICommand FocusSearch = new("Search", nameof(FocusSearch), typeof(Commands));
    public static readonly RoutedUICommand Shortcuts = new("Keyboard shortcuts", nameof(Shortcuts), typeof(Commands));
    public static readonly RoutedUICommand Settings = new("Settings", nameof(Settings), typeof(Commands));
}

public static class ComposeCommands
{
    public static readonly RoutedUICommand Send = new("Send", nameof(Send), typeof(ComposeCommands));
    public static readonly RoutedUICommand SaveDraft = new("Save draft", nameof(SaveDraft), typeof(ComposeCommands));
}
