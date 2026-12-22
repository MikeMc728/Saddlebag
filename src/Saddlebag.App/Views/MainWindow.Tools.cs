using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Saddlebag.Core.Storage;
using Saddlebag.Services;
using Saddlebag.ViewModels;

namespace Saddlebag.Views;

/// <summary>Archive, print, the row hover buttons and the Tools menu.</summary>
public partial class MainWindow
{
    // ---------------------------------------------------------------- archive

    /// <summary>
    /// Out of the inbox but kept: into the account's Archive folder (All Mail on Gmail, which just drops the
    /// Inbox label), or a folder called Archive, made the first time if there isn't one.
    /// </summary>
    private async void ArchiveItems(List<MessageItem> items)
    {
        // Already archived (or in All Mail) stays put.
        items = items.Where(i => i.Row.FolderRole is not FolderRoles.Archive and not FolderRoles.All).ToList();
        if (items.Count == 0) { StatusText.Text = "Already in the archive"; return; }
        RemoveFromList(items);
        var rows = items.SelectMany(i => i.Rows).ToList();
        await RunUndoableAsync($"Archiving {Messages(rows.Count)}", $"Archived {Messages(rows.Count)}", async () =>
        {
            var moved = new List<Core.Sync.MovedMessage>();
            foreach (var group in rows.GroupBy(r => r.AccountId))
            {
                var dest = await ArchiveFolderAsync(group.Key);
                var move = group.Where(r => r.FolderId != dest.Id).ToList();
                if (move.Count > 0) moved.AddRange(await AppServices.Actions.MoveAsync(move, dest));
            }
            return moved;
        });
        RefreshAll();
    }

    private static async Task<FolderInfo> ArchiveFolderAsync(string accountId)
    {
        var account = AppServices.Accounts.Get(accountId) ?? throw new InvalidOperationException("That message's account no longer exists.");
        if (ArchiveFolderOf(accountId) is { } found) return found;
        await AppServices.Actions.CreateFolderAsync(account, null, "Archive");
        return ArchiveFolderOf(accountId) ?? throw new InvalidOperationException("Couldn't make an Archive folder.");
    }

    /// <summary>The account's archive (Archive role, then All Mail, then a folder called Archive), if it has one yet.</summary>
    internal static FolderInfo? ArchiveFolderOf(string accountId)
    {
        var folders = AppServices.Index.GetFolders(accountId).Where(f => f.Selectable).ToList();
        return folders.FirstOrDefault(f => f.Role == FolderRoles.Archive)
            ?? folders.FirstOrDefault(f => f.Role == FolderRoles.All)
            ?? folders.FirstOrDefault(f => f.Name.Equals("Archive", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Takes messages out of the list; if the selection went with them, the next one along is selected.</summary>
    private void RemoveFromList(List<MessageItem> items)
    {
        var wasSelected = items.Any(MessageList.SelectedItems.Contains);
        var index = items.Max(_messages.IndexOf);
        foreach (var i in items) _messages.Remove(i);
        if (!wasSelected) return;
        if (_messages.Count > 0)
        {
            var next = _messages[Math.Min(Math.Max(0, index - items.Count + 1), _messages.Count - 1)];
            MessageList.SelectedItem = next;
            MessageList.ScrollIntoView(next);
        }
        else ClearReader();
    }

    // ------------------------------------------------------------ row buttons

    private static MessageItem? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as MessageItem;

    private void RowArchive_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } item) ArchiveItems(ActOn(item));
    }

    private void RowDelete_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } item) DeleteItems(ActOn(item));
    }

    private async void RowRead_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } item) await SetFlagsAsync([item], MailFlags.Seen, item.IsUnread);
    }

    /// <summary>A button on a row that's part of a multi-selection acts on the whole selection; otherwise just that row.</summary>
    private List<MessageItem> ActOn(MessageItem item) =>
        MessageList.SelectedItems.Contains(item) ? Selected() : [item];

    // ------------------------------------------------------------------ print

    private void PrintShown()
    {
        if (_shown is null || Reader.CoreWebView2 is null || Reader.Visibility != Visibility.Visible)
        {
            StatusText.Text = "Open a message to print it";
            return;
        }
        // The page carries a print-only header (from, to, date, subject) and prints black on white.
        try { Reader.CoreWebView2.ShowPrintUI(CoreWebView2PrintDialogKind.Browser); }
        catch (Exception ex) { Log.Error("Print", ex); StatusText.Text = "Couldn't print: " + ex.Message; }
    }

    // ------------------------------------------------------------- tools menu

    /// <summary>The menu button: everything that isn't about the mail in front of you.</summary>
    private void Menu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = MenuButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        MenuItem Item(string header, string tip, Action click, bool enabled = true, string? icon = null)
        {
            var mi = new MenuItem { Header = header, ToolTip = tip, IsEnabled = enabled };
            if (icon is not null) mi.Icon = new TextBlock { Text = icon, Style = (Style)FindResource("IconText"), Margin = new Thickness(0) };
            mi.Click += (_, _) => click();
            return mi;
        }
        menu.Items.Add(Item("Accounts…", "Add or change mail accounts", () => Accounts_Click(this, e), icon: "\uE77B"));
        menu.Items.Add(Item("Contacts…", "Address book", () => Contacts_Click(this, e), icon: "\uE779"));
        menu.Items.Add(Item("Rules…", "Sort mail into folders automatically", () => Rules_Click(this, e), icon: "\uE71C"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Clean up senders…", "Who fills your inbox: unsubscribe, mark read or delete per sender",
            () => CleanupWindow.ShowFor(this), icon: "\uE90F"));
        menu.Items.Add(Item("Moving to a new address…", "Everyone still writing to an old address, with a tick for each one you've updated",
            () => AddressMoveWindow.ShowFor(this), icon: "\uE8AB"));
        menu.Items.Add(Item("Print this message", "Ctrl+P", PrintShown, _shown is not null, icon: "\uE749"));
        menu.Items.Add(new Separator());
        var settings = Item("Settings…", "Theme, layout, reading, writing, notifications, contacts sync, backup", () => SettingsWindow.ShowFor(this), icon: "\uE713");
        settings.InputGestureText = "Ctrl+,";
        menu.Items.Add(settings);
        var keys = Item("Keyboard shortcuts", "Every key Saddlebag knows", () => ShortcutsWindow.ShowFor(this), icon: "\uE765");
        keys.InputGestureText = "F1";
        menu.Items.Add(keys);
        menu.Items.Add(Item("About Saddlebag", "Version, updates, help, and the project on GitHub", () => AboutWindow.ShowFor(this), icon: "\uE946"));
        menu.IsOpen = true;
    }

    // ------------------------------------------------------ narrow toolbar

private List<TextBlock>? _leftLabels, _rightLabels;
    private double _toolsFullWidth, _rightLabelsWidth, _leftLabelsWidth;
    private int _toolsLevel; // 0 all names, 1 right-hand names hidden, 2 all names hidden (and a shorter search box)

    private bool _toolsCompact => _toolsLevel > 0;

    /// <summary>
    /// When the window is too narrow for every button with its name, the names go: first on the right-hand
    /// buttons (Rules, Contacts, Settings…), then the mail buttons too. Icons stay, with their tooltips.
    /// </summary>
    private void ToolbarDock_SizeChanged(object sender, SizeChangedEventArgs e) => FitToolbar();

    private void FitToolbar()
    {
        if (_leftLabels is null)
        {
            var icon = (Style)FindResource("IconText");
            List<TextBlock> Labels(Panel p) => p.Children.OfType<ContentControl>().Select(b => b.Content).OfType<Panel>()
                .SelectMany(x => x.Children.OfType<TextBlock>()).Where(t => t.Style != icon).ToList();
            _leftLabels = Labels(LeftTools);
            _rightLabels = Labels(RightTools);
        }
        if (_toolsLevel == 0)
        {
            // Widths are taken while every name shows.
            var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
            LeftTools.Measure(inf);
            RightTools.Measure(inf);
            _toolsFullWidth = LeftTools.DesiredSize.Width + RightTools.DesiredSize.Width;
            _leftLabelsWidth = _leftLabels.Sum(t => t.DesiredSize.Width + t.Margin.Left + t.Margin.Right);
            _rightLabelsWidth = _rightLabels!.Sum(t => t.DesiredSize.Width + t.Margin.Left + t.Margin.Right);
        }
        var room = ToolbarDock.ActualWidth - 4;
        var level = _toolsFullWidth <= room ? 0 : _toolsFullWidth - _rightLabelsWidth <= room ? 1 : 2;
        if (level == _toolsLevel) return;
        _toolsLevel = level;
        foreach (var t in _rightLabels!) t.Visibility = level >= 1 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var t in _leftLabels) t.Visibility = level >= 2 ? Visibility.Collapsed : Visibility.Visible;
        if (SearchBox.Parent is FrameworkElement search) search.Width = level >= 2 ? 220 : 300;
    }

    // ------------------------------------------- used by the tool windows

    /// <summary>Shows search results in the main list (and brings the window forward).</summary>
    public void ShowSearch(string query)
    {
        BringToFront();
        SearchBox.Text = query;
        _searchTimer.Stop();
        LoadMessages();
    }

    /// <summary>Reloads the list and counts after a tool window changed mail.</summary>
    public void RefreshMail() => RefreshAll();
}
