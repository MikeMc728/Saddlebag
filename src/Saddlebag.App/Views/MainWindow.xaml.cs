using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using MimeKit;
using Saddlebag.Core;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Import;
using Saddlebag.Core.Rendering;
using Saddlebag.Core.Storage;
using Saddlebag.Core.Sync;
using Saddlebag.Services;
using Saddlebag.ViewModels;
using WinForms = System.Windows.Forms;

namespace Saddlebag.Views;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<FolderNode> _roots = new();
    private readonly ObservableCollection<MessageItem> _messages = new();
    private readonly ObservableCollection<MessageItem> _conversation = new();
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly Dictionary<string, AccountStatus> _statuses = new();
    private readonly Dictionary<GridViewColumn, string> _columnKeys = new();

    private FolderNode? _currentNode;
    private MessageItem? _shown;
    private MimeMessage? _shownMime;
    private long _remoteAllowedFor = -1;
    private bool _readerReady;
    private bool _rebuilding;
    private bool _showingConversation;
    private int _showVersion;
    private WinForms.NotifyIcon? _tray;
    private System.Drawing.Icon? _trayIcon, _trayIconUnread;
    private int _badgeCount = -1;
    private bool _syncStatusShown;
    /// <summary>What the last new-mail pop-up was about: clicking it opens this.</summary>
    private (long FolderId, long? LocationId)? _notified;
    /// <summary>With "unread only" on, messages opened since entering the folder stay listed.</summary>
    private readonly HashSet<long> _sticky = new();

    public MainWindow()
    {
        InitializeComponent();
        FolderTree.ItemsSource = _roots;
        MessageList.ItemsSource = _messages;
        ConversationList.ItemsSource = _conversation;

        CommandBindings.Add(new CommandBinding(Commands.GetMail, (_, _) => AppServices.Sync.SyncNow()));
        CommandBindings.Add(new CommandBinding(Commands.Write, (_, _) => ComposeWindow.New(CurrentAccount()).Show()));
        CommandBindings.Add(new CommandBinding(Commands.Reply, (_, _) => Respond(ComposeMode.Reply), HasOneSelected));
        CommandBindings.Add(new CommandBinding(Commands.ReplyAll, (_, _) => Respond(ComposeMode.ReplyAll), HasOneSelected));
        CommandBindings.Add(new CommandBinding(Commands.Forward, (_, _) => Respond(ComposeMode.Forward), HasOneSelected));
        CommandBindings.Add(new CommandBinding(Commands.Delete, (_, _) => DeleteSelected(), HasSelection));
        CommandBindings.Add(new CommandBinding(Commands.ToggleRead, (_, _) => ToggleSelected(MailFlags.Seen), HasSelection));
        CommandBindings.Add(new CommandBinding(Commands.ToggleFlag, (_, _) => ToggleSelected(MailFlags.Flagged), HasSelection));
        CommandBindings.Add(new CommandBinding(Commands.Archive, (_, _) => ArchiveItems(Selected()), HasSelection));
        CommandBindings.Add(new CommandBinding(Commands.Print, (_, _) => PrintShown(), (_, e) => e.CanExecute = _shown is not null));
        CommandBindings.Add(new CommandBinding(Commands.FocusSearch, (_, _) => { SearchBox.Focus(); SearchBox.SelectAll(); }));
        CommandBindings.Add(new CommandBinding(Commands.Shortcuts, (_, _) => ShortcutsWindow.ShowFor(this)));
        CommandBindings.Add(new CommandBinding(Commands.Settings, (_, _) => SettingsWindow.ShowFor(this)));

        _refreshTimer.Tick += (_, _) => { _refreshTimer.Stop(); RefreshAll(); };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); LoadMessages(); };

        _columnKeys[ColUnread] = "Unread";
        _columnKeys[ColFlag] = "Flag";
        _columnKeys[ColAttach] = "Attach";
        _columnKeys[ColFrom] = "From";
        _columnKeys[ColSubject] = "Subject";
        _columnKeys[ColAccount] = "Account";
        _columnKeys[ColDate] = "Date";
        _columnKeys[ColTo] = "To";
        _columnKeys[ColFolder] = "Folder";
        _columnKeys[ColSize] = "Size";
        Columns.ColumnHeaderContextMenu = new ContextMenu();
        Columns.ColumnHeaderContextMenu.Opened += (_, _) => FillColumnMenu();
        ApplyColumns();
        MessageList.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(ColumnHeader_Click));

        RestoreWindowBounds();
        ConversationToggle.IsChecked = AppServices.Settings.GroupConversations;
        ImagesToggle.IsChecked = AppServices.Settings.ShowImages;
        UnreadToggle.IsChecked = AppServices.Settings.UnreadOnly;
        TaskbarItemInfo = new System.Windows.Shell.TaskbarItemInfo();
        ApplyLayout();
        UpdateSortIndicators();

        Loaded += OnLoaded;
        Closing += OnClosing;
        StateChanged += OnStateChanged;
    }

    // ------------------------------------------------------------- startup

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppServices.Sync.FoldersChanged += _ => Dispatcher.BeginInvoke(() => { _refreshTimer.Stop(); _refreshTimer.Start(); });
        AppServices.Sync.StatusChanged += s => Dispatcher.BeginInvoke(() => OnStatus(s));
        AppServices.Sync.NewMail += (a, ids) => Dispatcher.BeginInvoke(() => OnNewMail(a, ids));
        AppServices.Sync.QuotaChanged += (id, q) => Dispatcher.BeginInvoke(() => OnQuota(id, q));
        AppServices.Accounts.Changed += (_, _) => Dispatcher.BeginInvoke(() => { BuildTree(); RefreshAll(); });
        AppServices.Problem += what => Dispatcher.BeginInvoke(() => StatusText.Text = what + ".");

        SetupTray();
        StartBackups();
        StartContactSync();
        _ = Task.Run(ScanOldBounces).ContinueWith(_ => Dispatcher.BeginInvoke(RefreshAll));
        if (App.StartInTray && _tray is not null) Hide(); // started with Windows: stay in the tray
        SeedSavedSearches();
        SearchBox.ToolTip = "Search every account (Ctrl+K). Esc clears.\n\n" + Core.Storage.MailQuery.Help;
        BuildTree();
        var start = _roots.FirstOrDefault();
        if (start is not null) start.IsSelected = true;

        await InitReaderAsync();
        AppServices.Sync.Start();
        StartUpdateChecks();
        StartSnoozeTimer();
        StartOutbox();

        if (AppServices.Accounts.All.Count == 0)
            await Dispatcher.InvokeAsync(FirstRun, DispatcherPriority.Background);
    }

    private void FirstRun()
    {
        var profiles = ThunderbirdImporter.FindProfiles();
        if (profiles.Count > 0 &&
            MessageBox.Show(this, "Welcome to Saddlebag.\n\nThunderbird is set up on this PC. Import its accounts, saved passwords and address books?",
                "Saddlebag", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            AccountsWindow.ImportFromThunderbird(this);
        }
        new AccountsWindow { Owner = this }.ShowDialog();
    }

    private async Task InitReaderAsync()
    {
        try
        {
            var bg = (System.Windows.Media.Color)FindResource("ReaderBackground");
            Reader.DefaultBackgroundColor = System.Drawing.Color.FromArgb(bg.A, bg.R, bg.G, bg.B);
            var env = await AppServices.WebEnvironment;
            await Reader.EnsureCoreWebView2Async(env);
            Reader.AllowExternalDrop = false; // a dropped file would open in the viewer
            var core = Reader.CoreWebView2;
            var s = core.Settings;
            s.IsScriptEnabled = false;
            s.AreDevToolsEnabled = false;
            s.AreDefaultScriptDialogsEnabled = false;
            s.IsWebMessageEnabled = false;
            s.AreHostObjectsAllowed = false;
            s.IsGeneralAutofillEnabled = false;
            s.IsPasswordAutosaveEnabled = false;
            s.IsStatusBarEnabled = true; // shows where a link really goes
            s.IsZoomControlEnabled = true;
            // Emails are shown on white as their senders designed them. If we reported the app's dark
            // mode, emails with dark-mode styles would switch to white text on our white page.
            core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Light;

            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                var uri = e.Request.Uri;
                var remote = uri.StartsWith("http:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("https:", StringComparison.OrdinalIgnoreCase);
                if (remote && (_shown is null || _remoteAllowedFor != _shown.Row.Id))
                    e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "");
            };
            core.NavigationStarting += (_, e) =>
            {
                if (IsInternal(e.Uri)) return;
                e.Cancel = true;
                OpenLink(e.Uri);
            };
            core.StatusBarTextChanged += (_, _) => OnReaderStatusText(core.StatusBarText);
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                OpenLink(e.Uri);
            };
            _readerReady = true;
        }
        catch (Exception ex)
        {
            Log.Error("WebView2", ex);
            StatusText.Text = "Couldn't start the message viewer (WebView2): " + ex.Message;
        }
    }

    private static bool IsInternal(string uri) =>
        uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
        (uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase) &&
         new Uri(uri).LocalPath.StartsWith(AppPaths.TempDir, StringComparison.OrdinalIgnoreCase));

    private void OpenLink(string uri)
    {
        if (uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            ComposeWindow.FromMailto(uri, CurrentAccount()).Show();
            return;
        }
        if ((uri.StartsWith("http:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("https:", StringComparison.OrdinalIgnoreCase))
            && Uri.TryCreate(uri, UriKind.Absolute, out var u) && ConfirmLink(u))
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
    }

    // --------------------------------------------------------------- layout

    /// <summary>Reader below the list (classic) or beside it.</summary>
    private void ApplyLayout()
    {
        var s = AppServices.Settings;
        ContentGrid.RowDefinitions.Clear();
        ContentGrid.ColumnDefinitions.Clear();
        if (s.ReaderBelow)
        {
            ContentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Math.Max(150, s.ListPaneHeight)), MinHeight = 120 });
            ContentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            ContentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 150 });
            Place(ListPanel, 0, 0); Place(ContentSplitter, 1, 0); Place(ReaderPanel, 2, 0);
            ContentSplitter.Height = 4; ContentSplitter.Width = double.NaN;
            ContentSplitter.ResizeDirection = GridResizeDirection.Rows;
            LayoutIcon.Text = "";
        }
        else
        {
            ContentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(300, s.ListPaneWidth)), MinWidth = 280 });
            ContentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ContentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });
            Place(ListPanel, 0, 0); Place(ContentSplitter, 0, 1); Place(ReaderPanel, 0, 2);
            ContentSplitter.Width = 4; ContentSplitter.Height = double.NaN;
            ContentSplitter.ResizeDirection = GridResizeDirection.Columns;
            LayoutIcon.Text = "";
        }

        static void Place(UIElement e, int row, int col)
        {
            Grid.SetRow(e, row);
            Grid.SetColumn(e, col);
        }
        ApplyListStyle();
    }

    private void SaveContentSize()
    {
        var s = AppServices.Settings;
        if (s.ReaderBelow && ContentGrid.RowDefinitions.Count > 0) s.ListPaneHeight = ContentGrid.RowDefinitions[0].ActualHeight;
        if (!s.ReaderBelow && ContentGrid.ColumnDefinitions.Count > 0) s.ListPaneWidth = ContentGrid.ColumnDefinitions[0].ActualWidth;
    }

    /// <summary>Layout menu: where the message goes, plus the other view options.</summary>
    private void Layout_Click(object sender, RoutedEventArgs e)
    {
        var s = AppServices.Settings;
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.Items.Add(Item("Message below the list", s.ReaderBelow, () => SetReaderBelow(true)));
        menu.Items.Add(Item("Message on the right", !s.ReaderBelow, () => SetReaderBelow(false)));
        menu.Items.Add(new Separator());
        foreach (var (key, label) in ListStyles)
            menu.Items.Add(Item("List: " + label, s.ListStyle == key, () => SetListStyle(key)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Group into conversations", s.GroupConversations, () => SetConversations(!s.GroupConversations)));
        menu.Items.Add(Item("Unread only", s.UnreadOnly, () => SetUnreadOnly(!s.UnreadOnly)));
        menu.Items.Add(Item("Show images included in emails", s.ShowImages, () => SetShowImages(!s.ShowImages)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("All settings…", false, () => SettingsWindow.ShowFor(this)));
        menu.IsOpen = true;

        static MenuItem Item(string header, bool isChecked, Action click)
        {
            var mi = new MenuItem { Header = header, IsChecked = isChecked };
            mi.Click += (_, _) => click();
            return mi;
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => SettingsWindow.ShowFor(this);

    // Used by the settings window and the layout menu. The toggles' own handlers save and reload.
    public void SetReaderBelow(bool below)
    {
        if (AppServices.Settings.ReaderBelow == below) return;
        SaveContentSize();
        AppServices.Settings.ReaderBelow = below;
        AppServices.Settings.Save();
        ApplyLayout();
    }

    public void SetConversations(bool on) => ConversationToggle.IsChecked = on;
    public void SetUnreadOnly(bool on) => UnreadToggle.IsChecked = on;
    public void SetShowImages(bool on) => ImagesToggle.IsChecked = on;

    /// <summary>The subject column takes whatever width the others leave.</summary>
    private void MessageList_SizeChanged(object sender, SizeChangedEventArgs e) => FitSubjectColumn();

    private void FitSubjectColumn()
    {
        var others = Columns.Columns.Where(c => c != ColSubject).Sum(c => double.IsNaN(c.Width) ? c.ActualWidth : c.Width);
        var available = MessageList.ActualWidth - others - SystemParameters.VerticalScrollBarWidth - 12;
        // Shrinks too (the list gets much narrower when the message moves to the right), but stays readable.
        if (MessageList.ActualWidth > 0) ColSubject.Width = Math.Max(160, available);
    }

    // -------------------------------------------------------------- sorting

    private void ColumnHeader_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Column: { } col } || !_columnKeys.TryGetValue(col, out var key)) return;
        var s = AppServices.Settings;
        if (s.SortColumn == key) s.SortDescending = !s.SortDescending;
        else
        {
            s.SortColumn = key;
            // Newest, unread, flagged and with-attachment first; text A→Z.
            s.SortDescending = key is "Date" or "Unread" or "Flag" or "Attach" or "Size";
        }
        s.Save();
        UpdateSortIndicators();
        LoadMessages(keepSelection: true);
    }

    private void UpdateSortIndicators()
    {
        var s = AppServices.Settings;
        foreach (var (col, key) in _columnKeys)
        {
            if (col.Header is not string && col.Header is not null) continue; // icon headers
            var label = key switch { "Unread" => "●", "Flag" => "⚑", "Attach" => "📎", "From" => FromHeader(), _ => key };
            col.Header = key == s.SortColumn ? $"{label} {(s.SortDescending ? "▼" : "▲")}" : label;
        }
        UpdateSortButton();
    }

    private string FromHeader() => _currentNode?.Role is FolderRoles.Sent or FolderRoles.Drafts && SearchBox.Text.Length == 0 ? "To" : "From";

    private IEnumerable<MessageItem> Sort(IEnumerable<MessageItem> items)
    {
        var s = AppServices.Settings;
        Func<MessageItem, object> key = s.SortColumn switch
        {
            "From" => i => i.Correspondent.ToLowerInvariant(),
            "Subject" => i => i.SortSubject.ToLowerInvariant(),
            "Account" => i => i.AccountName ?? "",
            "Unread" => i => i.IsUnread,
            "Flag" => i => i.IsFlagged,
            "Attach" => i => i.HasAttachments,
            "To" => i => i.ToText.ToLowerInvariant(),
            "Folder" => i => i.FolderName.ToLowerInvariant(),
            "Size" => i => i.Row.Size,
            _ => i => i.Row.Date,
        };
        var ordered = s.SortDescending ? items.OrderByDescending(key) : items.OrderBy(key);
        return s.SortColumn == "Date" ? ordered : ordered.ThenByDescending(i => i.Row.Date);
    }

    // ---------------------------------------------------------- folder tree

    private void BuildTree()
    {
        var expanded = _roots.SelectMany(r => r.SelfAndDescendants()).Where(n => n.IsExpanded).Select(NodeKey).ToHashSet();
        var selectedKey = _currentNode is null ? null : NodeKey(_currentNode);
        var firstBuild = _roots.Count == 0;

        // Clearing the tree fires selection events for nodes that are going away; ignore those.
        _rebuilding = true;
        try { FillTree(expanded, firstBuild); }
        finally { _rebuilding = false; }

        var reselect = selectedKey is null ? null : _roots.SelectMany(r => r.SelfAndDescendants()).FirstOrDefault(n => NodeKey(n) == selectedKey);
        if (reselect is not null)
        {
            _currentNode = reselect;
            // Containers are generated later; select once they exist.
            Dispatcher.BeginInvoke(() => reselect.IsSelected = true, DispatcherPriority.Loaded);
        }
        RefreshCounts();
    }

    private void FillTree(HashSet<string> expanded, bool firstBuild)
    {
        _roots.Clear();
        _roots.Add(new FolderNode { Kind = FolderNodeKind.Unified, Name = "All inboxes", Role = FolderRoles.Inbox });

        foreach (var account in AppServices.Accounts.All)
        {
            var node = new FolderNode { Kind = FolderNodeKind.Account, Name = account.ToString(), AccountId = account.Id, Selectable = false };
            var folders = AppServices.Index.GetFolders(account.Id);
            var byPath = new Dictionary<string, FolderNode>();
            var ordered = folders.OrderBy(f => f.Path.Count(c => f.Delimiter is { Length: 1 } d && c == d[0]))
                                 .ThenBy(f => FolderRoles.Rank(f.Role))
                                 .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var f in ordered)
            {
                var fn = new FolderNode
                {
                    Kind = FolderNodeKind.Folder, Name = f.Role == FolderRoles.Inbox ? "Inbox" : f.Name, AccountId = account.Id,
                    FolderId = f.Id, Path = f.Path, Role = f.Role, Selectable = f.Selectable,
                };
                byPath[f.Path] = fn;
                var parent = f.ParentPath is { } pp && byPath.TryGetValue(pp, out var p) ? p.Children : node.Children;
                parent.Add(fn);
            }
            node.IsExpanded = firstBuild || expanded.Contains(NodeKey(node));
            foreach (var d in node.SelfAndDescendants().Skip(1)) d.IsExpanded = expanded.Contains(NodeKey(d));
            if (_statuses.TryGetValue(account.Id, out var st)) { node.Status = st.Text; node.StatusIsError = st.Error; }
            if (AppServices.Sync.QuotaOf(account.Id) is { } quota) ShowQuota(node, quota);
            _roots.Add(node);
        }
        AddSavedSearchNodes(expanded, firstBuild);
    }

    private static string NodeKey(FolderNode n) => $"{n.Kind}|{n.AccountId}|{n.FolderId}|{n.Role}|{n.Query}";

    private void RefreshCounts()
    {
        var counts = AppServices.Index.UnreadCounts();
        foreach (var n in _roots.SelectMany(r => r.SelfAndDescendants()))
        {
            n.Unread = n.Kind switch
            {
                FolderNodeKind.Unified => AppServices.Index.UnreadCountByRole(FolderRoles.Inbox),
                FolderNodeKind.Search when n.Query is { } q => SearchUnread(q),
                FolderNodeKind.Folder when n.FolderId is long id && n.Role is not (FolderRoles.All or FolderRoles.Important or FolderRoles.Trash or FolderRoles.Junk or FolderRoles.Sent or FolderRoles.Drafts)
                    => counts.GetValueOrDefault(id),
                _ => 0,
            };
        }
        var total = _roots.FirstOrDefault()?.Unread ?? 0;
        Title = total > 0 ? $"Saddlebag ({total} unread)" : "Saddlebag";
        UpdateBadges(total);
    }

    /// <summary>Unread count on the taskbar button and a dot on the tray icon.</summary>
    private void UpdateBadges(int total)
    {
        if (total == _badgeCount) return;
        _badgeCount = total;
        if (TaskbarItemInfo is not null)
        {
            TaskbarItemInfo.Overlay = total > 0 ? MakeBadge(total) : null;
            TaskbarItemInfo.Description = total > 0 ? $"{total} unread" : "";
        }
        if (_tray is not null)
        {
            _tray.Text = total > 0 ? $"Saddlebag - {total} unread" : "Saddlebag";
            var icon = total > 0 ? _trayIconUnread ?? _trayIcon : _trayIcon;
            if (icon is not null) _tray.Icon = icon;
        }
    }

    private System.Windows.Media.ImageSource MakeBadge(int count)
    {
        // The overlay shows at 16x16 DIPs; draw at 32 px so it stays sharp on scaled screens.
        const int size = 32;
        var text = count > 99 ? "99+" : count.ToString();
        var accent = (System.Windows.Media.Brush)FindResource("AccentBrush");
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawEllipse(accent, null, new Point(size / 2.0, size / 2.0), size / 2.0, size / 2.0);
            var ft = new System.Windows.Media.FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new System.Windows.Media.Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                text.Length switch { 1 => 22, 2 => 18, _ => 13 }, System.Windows.Media.Brushes.Black, 1.0);
            dc.DrawText(ft, new Point((size - ft.Width) / 2, (size - ft.Height) / 2));
        }
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(size, size, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(dv);
        bmp.Freeze();
        return bmp;
    }

    private void RefreshAll()
    {
        var folderIds = AppServices.Index.GetFolders().Select(f => f.Id).ToHashSet();
        var shownIds = _roots.SelectMany(r => r.SelfAndDescendants()).Where(n => n.FolderId.HasValue).Select(n => n.FolderId!.Value).ToHashSet();
        if (!folderIds.SetEquals(shownIds)) BuildTree();
        else RefreshCounts();
        LoadMessages(keepSelection: true);
    }

    private void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_rebuilding || e.NewValue is not FolderNode node) return;
        if (!node.Selectable && node.Kind == FolderNodeKind.Account)
        {
            // Clicking an account shows its inbox (only when it's really you clicking).
            if (!FolderTree.IsKeyboardFocusWithin) return;
            var inbox = node.Children.FirstOrDefault(c => c.Role == FolderRoles.Inbox);
            if (inbox is not null) { node.IsExpanded = true; inbox.IsSelected = true; return; }
        }
        if (!node.Selectable) return;
        if (node != _currentNode) _sticky.Clear();
        _currentNode = node;
        if (SearchBox.Text.Length > 0) SearchBox.Text = ""; // leaving search
        LoadMessages();
    }

    internal AccountConfig? CurrentAccount()
    {
        var id = _shown?.Row.AccountId ?? _currentNode?.AccountId;
        return (id is null ? null : AppServices.Accounts.Get(id)) ?? AppServices.Accounts.All.FirstOrDefault();
    }

    // ---------------------------------------------------------- message list

    private void LoadMessages(bool keepSelection = false)
    {
        List<MessageRow> rows;
        var search = SearchBox.Text.Trim();
        var multiAccount = true;
        if (search.Length > 0)
        {
            rows = AppServices.Index.Search(search);
            ListTitle.Text = $"Search: {search}";
        }
        else if (_currentNode is null)
        {
            rows = new();
            ListTitle.Text = "";
        }
        else if (_currentNode.Kind == FolderNodeKind.Search)
        {
            rows = AppServices.Index.Search(_currentNode.Query ?? "");
            ListTitle.Text = _currentNode.Name;
        }
        else if (_currentNode.Kind == FolderNodeKind.Unified)
        {
            rows = AppServices.Index.ListByRole(FolderRoles.Inbox);
            ListTitle.Text = _currentNode.Name;
        }
        else
        {
            rows = _currentNode.FolderId is long id ? AppServices.Index.ListFolder(id) : new();
            var acct = AppServices.Accounts.Get(_currentNode.AccountId!);
            ListTitle.Text = $"{_currentNode.Name}  ·  {acct}";
            multiAccount = false;
        }

        SaveSearchButton.Visibility = search.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowAccountColumn(multiAccount && AppServices.Accounts.All.Count > 1);
        UpdateSortIndicators();

        var names = AppServices.Accounts.All.ToDictionary(a => a.Id, a => a.ToString());
        var sentView = search.Length == 0 && _currentNode?.Role is FolderRoles.Sent or FolderRoles.Drafts;
        var existing = _messages.GroupBy(m => m.Key).ToDictionary(g => g.Key, g => g.First());

        // Build the items: one per message, or one per conversation.
        List<MessageItem> items;
        if (AppServices.Settings.GroupConversations)
        {
            items = rows.GroupBy(r => (r.ThreadKey, r.FolderId))
                .Select(g =>
                {
                    var thread = g.OrderByDescending(r => r.Date).ToList();
                    var key = "t" + g.Key.ThreadKey + "|" + g.Key.FolderId;
                    if (existing.TryGetValue(key, out var m)) { m.Update(thread[0], thread); return m; }
                    return new MessageItem(thread[0], names.GetValueOrDefault(thread[0].AccountId), sentView) { Thread = thread };
                }).ToList();
        }
        else
        {
            items = rows.Select(r =>
            {
                if (existing.TryGetValue("m" + r.LocationId, out var m)) { m.Update(r, null); return m; }
                return new MessageItem(r, names.GetValueOrDefault(r.AccountId), sentView);
            }).ToList();
        }
        // Inboxes can show just the mail from people you know, or just everything else.
        var inboxView = search.Length == 0 && _currentNode is { } cn && (cn.Kind == FolderNodeKind.Unified || cn.Role == FolderRoles.Inbox);
        InboxSplitPanel.Visibility = inboxView ? Visibility.Visible : Visibility.Collapsed;
        var split = inboxView ? AppServices.Settings.InboxView : "All";
        if (inboxView)
        {
            var known = AppServices.Index.KnownAddresses();
            bool FromPeople(MessageItem i) => i.Rows.Any(r => known.Contains(r.FromAddress.Trim()));
            int Unread(IEnumerable<MessageItem> list) => list.Sum(i => i.Rows.Count(r => !r.Flags.HasFlag(MailFlags.Seen)));
            var people = items.Where(FromPeople).ToList();
            var peopleUnread = Unread(people);
            var otherUnread = Unread(items.Except(people));
            PeopleCount.Text = peopleUnread > 0 ? peopleUnread.ToString("N0") : "";
            OtherCount.Text = otherUnread > 0 ? otherUnread.ToString("N0") : "";
            if (split == "People") items = people;
            else if (split == "Other") items = items.Except(people).ToList();
            var button = split switch { "People" => SplitPeople, "Other" => SplitOther, _ => SplitAll };
            if (button.IsChecked != true) { _syncingSplit = true; button.IsChecked = true; _syncingSplit = false; }
        }
        var unreadOnly = AppServices.Settings.UnreadOnly;
        if (unreadOnly)
            items = items.Where(i => i.IsUnread || i.Rows.Any(r => _sticky.Contains(r.LocationId))).ToList();
        items = Sort(items).ToList();

        var selected = keepSelection ? MessageList.SelectedItems.Cast<MessageItem>().Select(m => m.Key).ToHashSet() : new();
        if (!items.Select(i => i.Key).SequenceEqual(_messages.Select(m => m.Key)))
        {
            _messages.Clear();
            foreach (var m in items) _messages.Add(m);
            if (keepSelection)
                foreach (var m in _messages.Where(m => selected.Contains(m.Key))) MessageList.SelectedItems.Add(m);
            else if (_messages.Count > 0)
                MessageList.ScrollIntoView(_messages[0]);
        }

        EmptyListText.Visibility = _messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyListText.Text = search.Length > 0 ? "No matches"
                           : split == "People" ? (unreadOnly ? "No unread mail from people you know" : "No mail from people you know here")
                           : unreadOnly ? "No unread mail here" : "Nothing here";
        var unread = rows.Count(r => !r.Flags.HasFlag(MailFlags.Seen));
        var what = AppServices.Settings.GroupConversations ? $"{_messages.Count:N0} conversations ({rows.Count:N0} messages)" : $"{rows.Count:N0} messages";
        CountText.Text = unreadOnly ? $"Showing {_messages.Count:N0} {(AppServices.Settings.GroupConversations ? "conversations" : "messages")} with unread mail, of {rows.Count:N0}"
                       : unread > 0 ? $"{what}, {unread:N0} unread" : what;
        if (split != "All" && !unreadOnly)
            CountText.Text = $"Showing {_messages.Count:N0} {(split == "People" ? "from people you know" : "from everyone else")}, of {rows.Count:N0}";
    }

    // ---------------------------------------------------------- folder menu

    private FolderNode? _menuNode;

    /// <summary>Right-click targets the folder under the mouse without switching to it.</summary>
    private void FolderTree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _menuNode = Ancestor<TreeViewItem>(e.OriginalSource as DependencyObject)?.DataContext as FolderNode;
    }

    private void FolderTree_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        FolderMenu.Items.Clear();
        var node = _menuNode;

        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            FolderMenu.Items.Add(mi);
        }

        if (node?.Kind == FolderNodeKind.Unified)
        {
            Add("Mark all as read", () => MarkAllRead(node), node.Unread > 0);
            return;
        }
        if (node?.Kind is FolderNodeKind.Search or FolderNodeKind.SavedSearches)
        {
            FillSavedSearchMenu(node, Add);
            return;
        }
        if (node is null || node.AccountId is null) { e.Handled = true; return; }
        var account = AppServices.Accounts.Get(node.AccountId);
        var folder = node.FolderId is long id ? AppServices.Index.GetFolder(id) : null;
        if (account is null) { e.Handled = true; return; }
        var special = folder?.Role is not null;

        if (folder is null)
        {
            Add("Account settings…", () => OpenAccountSettings(account.Id));
            if (account.Kind != AccountKind.Local) Add("Get mail now", () => AppServices.Sync.SyncNow(account.Id));
            FolderMenu.Items.Add(new Separator());
        }
        if (folder is not null)
        {
            Add("Mark all as read", () => MarkAllRead(node));
            FolderMenu.Items.Add(new Separator());
        }
        Add($"New folder in {account}…", () => NewFolder(account, null));
        if (folder is not null)
        {
            Add($"New sub-folder in {node.Name}…", () => NewFolder(account, folder));
            FolderMenu.Items.Add(new Separator());
            Add("Rename…", () => RenameFolder(account, folder), !special);
            Add("Move to…", () => MoveFolder(account, folder), !special);
            Add("Delete…", () => DeleteFolder(account, folder), !special);
            FolderMenu.Items.Add(new Separator());
            Add($"Settings for {account}…", () => OpenAccountSettings(account.Id));
        }
    }

    private void OpenAccountSettings(string accountId) => new AccountsWindow(accountId) { Owner = this }.ShowDialog();

    private async void MarkAllRead(FolderNode node)
    {
        var rows = (node.Kind == FolderNodeKind.Unified ? AppServices.Index.ListByRole(FolderRoles.Inbox)
                    : node.Kind == FolderNodeKind.Search ? AppServices.Index.Search(node.Query ?? "")
                    : node.FolderId is long id ? AppServices.Index.ListFolder(id) : new())
                   .Where(r => !r.Flags.HasFlag(MailFlags.Seen)).ToList();
        if (rows.Count == 0) { StatusText.Text = $"Nothing unread in {node.Name}"; return; }
        if (rows.Count > 50 && MessageBox.Show(this, $"Mark {rows.Count:N0} messages in {node.Name} as read?", "Saddlebag",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await SetRowFlagsAsync(rows, MailFlags.Seen, true);
        RefreshAll();
    }

    private async void NewFolder(AccountConfig account, FolderInfo? parent)
    {
        var name = InputDialog.Ask(this, "New folder", parent is null ? $"Name of the new folder in {account}:" : $"Name of the new folder inside {parent.Name}:");
        if (string.IsNullOrWhiteSpace(name)) return;
        await RunAsync($"Creating {name}", () => AppServices.Actions.CreateFolderAsync(account, parent, name));
        BuildTree();
    }

    private async void RenameFolder(AccountConfig account, FolderInfo folder)
    {
        var name = InputDialog.Ask(this, "Rename folder", $"New name for {folder.Name}:", folder.Name);
        if (string.IsNullOrWhiteSpace(name) || name == folder.Name) return;
        await RunAsync($"Renaming {folder.Name}", () => AppServices.Actions.RenameFolderAsync(account, folder, name));
        BuildTree();
        RefreshAll();
    }

    private async void MoveFolder(AccountConfig account, FolderInfo folder)
    {
        var delim = folder.Delimiter ?? "/";
        var candidates = AppServices.Index.GetFolders(account.Id)
            .Where(f => f.Id != folder.Id && !f.Path.StartsWith(folder.Path + delim, StringComparison.Ordinal) && f.Path != folder.ParentPath)
            .Where(f => f.Role is not (FolderRoles.All or FolderRoles.Important or FolderRoles.Flagged))
            .OrderBy(f => FolderRoles.Rank(f.Role)).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();

        var list = new ListBox { Height = 360 };
        if (folder.ParentPath is not null) list.Items.Add(new ListBoxItem { Content = $"(top level of {account})", Tag = null });
        foreach (var f in candidates)
            list.Items.Add(new ListBoxItem { Content = f.Role == FolderRoles.Inbox ? "Inbox" : f.Path.Replace("INBOX" + delim, "Inbox" + delim), Tag = f });
        var ok = new Button { Content = "Move here", IsDefault = true, Padding = new Thickness(16, 5, 16, 5), Margin = new Thickness(0, 10, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 10, 0, 0) };
        var dlg = new Window
        {
            Title = $"Move {folder.Name} to…", Owner = this, Width = 420, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
            Content = new StackPanel
            {
                Margin = new Thickness(14),
                Children = { list, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } } },
            },
        };
        ok.Click += (_, _) => { if (list.SelectedItem is not null) dlg.DialogResult = true; };
        list.MouseDoubleClick += (_, _) => { if (list.SelectedItem is not null) dlg.DialogResult = true; };
        if (dlg.ShowDialog() != true || list.SelectedItem is not ListBoxItem item) return;

        await MoveFolderTo(account, folder, item.Tag as FolderInfo);
    }

    /// <summary>Moves a folder inside another (null = top level of the account).</summary>
    private async Task MoveFolderTo(AccountConfig account, FolderInfo folder, FolderInfo? dest)
    {
        await RunAsync($"Moving {folder.Name}", () => AppServices.Actions.MoveFolderAsync(account, folder, dest));
        BuildTree();
        RefreshAll();
    }

    private void Rules_Click(object sender, RoutedEventArgs e) =>
        RulesWindow.ShowFor(this, _currentNode?.AccountId ?? (MessageList.SelectedItem as MessageItem)?.Row.AccountId);

    /// <summary>Opens the rule editor with "From contains &lt;sender&gt;" filled in.</summary>
    private void MakeRule_Click(object sender, RoutedEventArgs e)
    {
        if (MessageList.SelectedItem is not MessageItem item) return;
        var addr = item.Row.FromAddress;
        var rule = new Core.Rules.Rule
        {
            Name = $"Mail from {(string.IsNullOrWhiteSpace(item.Row.FromName) ? addr : item.Row.FromName)}",
            Conditions = { new Core.Rules.RuleCondition { Field = Core.Rules.RuleField.From, Value = addr } },
            Actions = { new Core.Rules.RuleAction { Kind = Core.Rules.RuleActionKind.MoveTo } },
        };
        RulesWindow.ShowFor(this, item.Row.AccountId, rule);
    }

    private async void DeleteFolder(AccountConfig account, FolderInfo folder)
    {
        var count = AppServices.Index.ListFolder(folder.Id).Count;
        var what = count > 0 ? $"\n\nIts {count:N0} message(s) will be moved to Trash first." : "";
        if (MessageBox.Show(this, $"Delete the folder {folder.Name}?{what}", "Saddlebag", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (_currentNode?.FolderId == folder.Id && _roots.FirstOrDefault() is { } first) first.IsSelected = true;
        await RunAsync($"Deleting {folder.Name}", () => AppServices.Actions.DeleteFolderAsync(account, folder));
        BuildTree();
        RefreshAll();
    }

    // ---------------------------------------------------------------- columns

    private bool _accountApplies = true;

    private static readonly (string Key, string Label)[] ColumnChoices =
    [
        ("Unread", "Read / unread dot"), ("Flag", "Flag"), ("Attach", "Attachment"), ("From", "From"), ("To", "To"),
        ("Subject", "Subject"), ("Folder", "Folder"), ("Account", "Account"), ("Size", "Size"), ("Date", "Date"),
    ];

    private GridViewColumn ColumnFor(string key) => _columnKeys.First(kv => kv.Value == key).Key;

    /// <summary>The Account column only makes sense where several accounts are mixed (all inboxes, search).</summary>
    private void ShowAccountColumn(bool applies)
    {
        if (applies == _accountApplies) return;
        CaptureColumnOrder();
        _accountApplies = applies;
        ApplyColumns();
    }

    /// <summary>Lays out the columns the user picked, in their order.</summary>
    private void ApplyColumns()
    {
        var wanted = AppServices.Settings.Columns.Where(k => _columnKeys.ContainsValue(k)).Distinct().ToList();
        if (!wanted.Contains("Subject")) wanted.Add("Subject");
        Columns.Columns.Clear();
        foreach (var key in wanted)
            if (key != "Account" || _accountApplies) Columns.Columns.Add(ColumnFor(key));
        Dispatcher.BeginInvoke(FitSubjectColumn, DispatcherPriority.Loaded);
    }

    /// <summary>Remembers the order after the user drags headers around.</summary>
    private void CaptureColumnOrder()
    {
        var order = Columns.Columns.Select(c => _columnKeys[c]).ToList();
        var old = AppServices.Settings.Columns;
        if (old.Contains("Account") && !order.Contains("Account"))
        {
            var dateAt = order.IndexOf("Date");
            order.Insert(dateAt >= 0 ? dateAt : order.Count, "Account");
        }
        AppServices.Settings.Columns = order;
    }

    private void FillColumnMenu()
    {
        CaptureColumnOrder();
        var menu = Columns.ColumnHeaderContextMenu;
        menu.Items.Clear();
        menu.Items.Add(new MenuItem { Header = "Columns (drag headers to reorder)", IsEnabled = false });
        foreach (var (key, label) in ColumnChoices)
        {
            var item = new MenuItem
            {
                Header = key == "Account" ? label + " (in combined views)" : label,
                IsCheckable = true,
                IsChecked = AppServices.Settings.Columns.Contains(key),
                IsEnabled = key != "Subject",
            };
            item.Click += (_, _) => ToggleColumn(key, item.IsChecked);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var reset = new MenuItem { Header = "Reset to default" };
        reset.Click += (_, _) =>
        {
            AppServices.Settings.Columns = AppSettings.DefaultColumns.ToList();
            AppServices.Settings.Save();
            ApplyColumns();
        };
        menu.Items.Add(reset);
    }

    private void ToggleColumn(string key, bool show)
    {
        var cols = AppServices.Settings.Columns;
        if (show && !cols.Contains(key))
        {
            // Put it where it sits in the default layout, near its neighbours.
            var natural = ColumnChoices.Select(c => c.Key).ToList();
            var after = natural.Take(natural.IndexOf(key)).LastOrDefault(cols.Contains);
            cols.Insert(after is null ? 0 : cols.IndexOf(after) + 1, key);
        }
        else if (!show) cols.Remove(key);
        AppServices.Settings.Save();
        ApplyColumns();
        UpdateSortIndicators();
    }

    private void ConversationToggle_Click(object sender, RoutedEventArgs e)
    {
        AppServices.Settings.GroupConversations = ConversationToggle.IsChecked == true;
        AppServices.Settings.Save();
        _messages.Clear();
        LoadMessages();
    }

    private bool _syncingSplit;

    private void InboxSplit_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _syncingSplit) return;
        AppServices.Settings.InboxView = sender == SplitPeople ? "People" : sender == SplitOther ? "Other" : "All";
        AppServices.Settings.Save();
        LoadMessages(keepSelection: true);
    }

    private void UnreadToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        AppServices.Settings.UnreadOnly = UnreadToggle.IsChecked == true;
        AppServices.Settings.Save();
        _sticky.Clear();
        // Keep what's open in view when switching the filter on.
        foreach (var m in MessageList.SelectedItems.Cast<MessageItem>()) foreach (var r in m.Rows) _sticky.Add(r.LocationId);
        LoadMessages(keepSelection: true);
    }

    /// <summary>N: the next unread message after the selection (wrapping round).</summary>
    private void SelectNextUnread()
    {
        if (_messages.Count == 0) return;
        var start = MessageList.SelectedIndex;
        for (int step = 1; step <= _messages.Count; step++)
        {
            var m = _messages[(start + step + _messages.Count) % _messages.Count];
            if (!m.IsUnread || m == MessageList.SelectedItem) continue;
            MessageList.SelectedItem = m;
            MessageList.ScrollIntoView(m);
            (MessageList.ItemContainerGenerator.ContainerFromItem(m) as ListViewItem)?.Focus();
            return;
        }
        StatusText.Text = "No more unread mail here";
    }

    private void MessageList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        foreach (var m in e.AddedItems.OfType<MessageItem>()) foreach (var r in m.Rows) _sticky.Add(r.LocationId);
        if (MessageList.SelectedItems.Count == 1 && MessageList.SelectedItem is MessageItem item)
            ShowItem(item);
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>A list row was picked: show the message, or the conversation for a thread.</summary>
    private void ShowItem(MessageItem item)
    {
        if (AppServices.Settings.GroupConversations)
        {
            var thread = AppServices.Index.ListThread(item.Row.ThreadKey)
                .OrderBy(r => r.Date)
                .Select(r => new MessageItem(r, null))
                .ToList();
            if (thread.Count > 1)
            {
                _showingConversation = true;
                _conversation.Clear();
                foreach (var t in thread) _conversation.Add(t);
                ConversationTitle.Text = $"Conversation · {thread.Count} messages";
                ConversationPanel.Visibility = Visibility.Visible;
                // Open the oldest unread one, or the newest.
                var pick = thread.FirstOrDefault(t => t.IsUnread) ?? thread[^1];
                ConversationList.SelectedItem = pick;
                ConversationList.ScrollIntoView(pick);
                _showingConversation = false;
                if (_shown?.LocationId != pick.LocationId) _ = ShowMessageAsync(pick);
                return;
            }
        }
        ConversationPanel.Visibility = Visibility.Collapsed;
        _conversation.Clear();
        if (_shown?.LocationId != item.LocationId || item.Thread is not null) _ = ShowMessageAsync(item.Thread is null ? item : new MessageItem(item.Row));
    }

    private void ConversationList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_showingConversation || ConversationList.SelectedItem is not MessageItem item) return;
        if (_shown?.LocationId != item.LocationId) _ = ShowMessageAsync(item);
    }

    private void MessageList_KeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) { _ = UndoLastMoveAsync(); e.Handled = true; return; }
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        switch (e.Key)
        {
            case Key.Delete: DeleteSelected(); e.Handled = true; break;
            case Key.A: ArchiveItems(Selected()); e.Handled = true; break;
            case Key.M: ToggleSelected(MailFlags.Seen); e.Handled = true; break;
            case Key.S: ToggleSelected(MailFlags.Flagged); e.Handled = true; break;
            case Key.Enter: OpenSelectedInWindow(); e.Handled = true; break;
            case Key.N: SelectNextUnread(); e.Handled = true; break;
        }
    }

    private void MessageList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Only a double-click on a message (not on the scroll bar or a column heading).
        if (e.OriginalSource is DependencyObject d && FindAncestor<ListViewItem>(d) is not null) OpenSelectedInWindow();
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null and not T) d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    /// <summary>Double-click on a draft opens it in the editor.</summary>
    private void OpenSelectedDraft()
    {
        if (MessageList.SelectedItem is MessageItem { Row.FolderRole: FolderRoles.Drafts } item)
        {
            var mime = AppServices.Actions.LoadMessage(item.Row);
            ComposeWindow.FromDraft(item.Row, mime).Show();
        }
    }

    private List<MessageItem> Selected() => MessageList.SelectedItems.Cast<MessageItem>().ToList();

    private void HasSelection(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = MessageList.SelectedItems.Count > 0;
    private void HasOneSelected(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = MessageList.SelectedItems.Count == 1;

    private async void UnreadDot_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not MessageItem item) return;
        e.Handled = true;
        await SetFlagsAsync([item], MailFlags.Seen, item.IsUnread);
    }

    private async void FlagCell_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not MessageItem item) return;
        e.Handled = true;
        await SetFlagsAsync([item], MailFlags.Flagged, !item.IsFlagged);
    }

    // --------------------------------------------------------------- reader

    private async Task ShowMessageAsync(MessageItem item)
    {
        var version = ++_showVersion;
        _shown = item;
        try
        {
            var mime = await Task.Run(() => AppServices.Actions.LoadMessage(item.Row));
            if (version != _showVersion) return;
            _shownMime = mime;
            Render(item, mime);

            if (!item.Row.Flags.HasFlag(MailFlags.Seen))
            {
                await Task.Delay(400);
                if (version == _showVersion && !item.Row.Flags.HasFlag(MailFlags.Seen))
                    await SetRowFlagsAsync([item.Row], MailFlags.Seen, true);
            }
        }
        catch (FileNotFoundException)
        {
            StatusText.Text = "That message's file is missing from the store; it will be downloaded again on the next sync.";
        }
        catch (Exception ex)
        {
            Log.Error("Show message", ex);
            StatusText.Text = "Couldn't open message: " + ex.Message;
        }
    }

    private void Render(MessageItem item, MimeMessage mime)
    {
        var findings = CheckMessage(item, mime);
        ShowFindings(findings);
        // A forged message can borrow a trusted sender's address: don't load its images automatically.
        var danger = findings.Any(f => f.Level == Core.Security.CheckLevel.Danger);
        var allow = _remoteAllowedFor == item.Row.Id || (!danger && AppServices.Settings.IsTrusted(item.Row.FromAddress));
        if (allow) _remoteAllowedFor = item.Row.Id;
        ShowUnsubscribe(item, mime, danger);
        PrepareLinks(mime, item.Row.FromAddress, danger);
        ShowInvite(item, mime, danger);
        ShowBounces(item);
        var r = MessageRenderer.Render(mime, allowRemote: allow, allowInline: allow || AppServices.Settings.ShowImages, darkPlainText: Themes.Current.Dark);

        HdrSubject.Text = item.Subject;
        var from = mime.From.Mailboxes.FirstOrDefault();
        HdrFromName.Text = from?.Name is { Length: > 0 } n ? n : from?.Address ?? "";
        HdrFromAddr.Text = from?.Name is { Length: > 0 } ? $"  <{from.Address}>" : "";
        HdrDate.Text = item.Row.Date.ToString("ddd d MMM yyyy, HH:mm");
        HdrTo.Text = mime.To.Count > 0 ? "To: " + string.Join(", ", mime.To.Mailboxes.Select(m => m.ToString())) : "";
        HdrCc.Text = mime.Cc.Count > 0 ? "Cc: " + string.Join(", ", mime.Cc.Mailboxes.Select(m => m.ToString())) : "";
        HdrCc.Visibility = mime.Cc.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        AttachmentPanel.Children.Clear();
        foreach (var a in r.Attachments) AttachmentPanel.Children.Add(MakeAttachmentButton(a));
        if (r.Attachments.Count > 1)
        {
            var all = new Button { Content = "Save all…", Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 3, 10, 3) };
            all.Click += (_, _) => SaveAllAttachments(r.Attachments);
            AttachmentPanel.Children.Add(all);
        }
        AttachmentPanel.Visibility = r.Attachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        RemoteBar.Visibility = r.HasHiddenImages ? Visibility.Visible : Visibility.Collapsed;
        ReaderHeader.Visibility = Visibility.Visible;
        ReaderEmpty.Visibility = Visibility.Collapsed;

        if (!_readerReady) return;
        Reader.Visibility = Visibility.Visible;
        if (r.Html.Length < 1_500_000)
        {
            Reader.NavigateToString(r.Html);
        }
        else
        {
            var path = Path.Combine(AppPaths.TempDir, "view.html");
            File.WriteAllText(path, r.Html);
            Reader.CoreWebView2.Navigate(new Uri(path).AbsoluteUri);
        }
    }

    private static bool IsIncoming(MessageRow row) => row.FolderRole is not (FolderRoles.Sent or FolderRoles.Drafts);

    private List<Core.Security.CheckFinding> CheckMessage(MessageItem item, MimeMessage mime)
    {
        try { return AppServices.MailCheck.Analyze(mime, IsIncoming(item.Row)); }
        catch (Exception ex)
        {
            Log.Error("Mail check", ex);
            return new();
        }
    }

    /// <summary>The red (likely forged) or amber (be careful) bar above the message.</summary>
    private void ShowFindings(List<Core.Security.CheckFinding> findings)
    {
        CheckList.Children.Clear();
        if (findings.Count == 0) { CheckBar.Visibility = Visibility.Collapsed; return; }
        var danger = findings.Any(f => f.Level == Core.Security.CheckLevel.Danger);
        var accent = danger ? (System.Windows.Media.Brush)FindResource("ErrorBrush")
                            : (System.Windows.Media.Brush)FindResource("CautionBrush");
        CheckBar.Background = danger ? (System.Windows.Media.Brush)FindResource("DangerBarBrush")
                                     : (System.Windows.Media.Brush)FindResource("WarnBarBrush");
        CheckBar.BorderBrush = accent;
        CheckIcon.Foreground = accent;
        CheckList.Children.Add(new TextBlock
        {
            Text = danger ? "This message may be a fake. Don't click links or open attachments unless you're sure." : "Be careful with this message.",
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        });
        foreach (var f in findings)
            CheckList.Children.Add(new TextBlock { Text = "• " + f.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        CheckBar.Visibility = Visibility.Visible;
    }

    private void ClearReader()
    {
        _shown = null;
        _shownMime = null;
        CheckBar.Visibility = Visibility.Collapsed;
        BouncePanel.Visibility = Visibility.Collapsed;
        ConversationPanel.Visibility = Visibility.Collapsed;
        ReaderHeader.Visibility = Visibility.Collapsed;
        RemoteBar.Visibility = Visibility.Collapsed;
        Reader.Visibility = Visibility.Collapsed;
        ReaderEmpty.Visibility = Visibility.Visible;
    }

    private Button MakeAttachmentButton(AttachmentInfo a)
    {
        var size = a.Size > 0 ? $"  ({FormatSize(a.Size)})" : "";
        var b = new Button
        {
            Margin = new Thickness(0, 0, 6, 6),
            Padding = new Thickness(10, 3, 10, 3),
            ToolTip = "Click to open, right-click to save",
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Text = "", Style = (Style)FindResource("IconText") },
                    new TextBlock { Text = a.FileName + size },
                },
            },
        };
        b.Click += (_, _) => OpenAttachment(a);
        var menu = new ContextMenu();
        var open = new MenuItem { Header = "Open" };
        open.Click += (_, _) => OpenAttachment(a);
        var save = new MenuItem { Header = "Save as…" };
        save.Click += (_, _) => SaveAttachment(a);
        menu.Items.Add(open);
        menu.Items.Add(save);
        b.ContextMenu = menu;
        return b;
    }

    private static string FormatSize(long bytes) =>
        bytes >= 1048576 ? $"{bytes / 1048576.0:N1} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    internal void OpenAttachment(AttachmentInfo a)
    {
        var dir = Path.Combine(AppPaths.TempDir, "open", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, a.FileName);
        MessageRenderer.SaveAttachment(a, path);
        MarkFromInternet(path);
        // Judged by the name as saved (AttachmentKinds), so "invoice.exe." can't slip past as a file with no type.
        var warning = Core.Security.AttachmentKinds.IsProgram(a.FileName)
            ? $"{a.FileName} is a program. Programs sent by mail are a common way to spread malware.\n\nRun it anyway?"
            : Core.Security.AttachmentKinds.IsDiskImage(a.FileName)
                ? $"{a.FileName} is a disk image. Opening it shows the files inside, which can be programs; disk images are a common way to slip malware past checks.\n\nOpen it anyway?"
                : null;
        if (warning is not null && MessageBox.Show(this, warning, "Saddlebag", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    internal void SaveAttachment(AttachmentInfo a)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = a.FileName, InitialDirectory = DownloadsFolder() };
        if (dlg.ShowDialog(this) != true) return;
        MessageRenderer.SaveAttachment(a, dlg.FileName);
        MarkFromInternet(dlg.FileName);
        StatusText.Text = $"Saved {Path.GetFileName(dlg.FileName)}";
    }

    private void SaveAllAttachments(IReadOnlyList<AttachmentInfo> all)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = DownloadsFolder(), Title = "Save attachments to" };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var a in all)
        {
            var path = Path.Combine(dlg.FolderName, a.FileName);
            for (int i = 2; File.Exists(path); i++)
                path = Path.Combine(dlg.FolderName, $"{Path.GetFileNameWithoutExtension(a.FileName)} ({i}){Path.GetExtension(a.FileName)}");
            MessageRenderer.SaveAttachment(a, path);
            MarkFromInternet(path);
        }
        StatusText.Text = $"Saved {all.Count} attachments to {dlg.FolderName}";
    }

    private static string DownloadsFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// <summary>Adds the "came from the internet" mark so Windows/Office treat the file with care.</summary>
    private static void MarkFromInternet(string path)
    {
        try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void ShowImages_Click(object sender, RoutedEventArgs e)
    {
        if (_shown is null || _shownMime is null) return;
        _remoteAllowedFor = _shown.Row.Id;
        Render(_shown, _shownMime);
    }

    private void ImagesToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        AppServices.Settings.ShowImages = ImagesToggle.IsChecked == true;
        AppServices.Settings.Save();
        if (_shown is not null && _shownMime is not null) Render(_shown, _shownMime);
    }

    private void ViewHeaders_Click(object sender, RoutedEventArgs e)
    {
        var row = _shown?.Row ?? (MessageList.SelectedItem as MessageItem)?.Row;
        if (row is null) return;
        try { new HeadersWindow(AppServices.Blobs.Read(row.Blob), IsIncoming(row)) { Owner = this }.Show(); }
        catch (IOException ex) { StatusText.Text = "Couldn't read that message: " + ex.Message; }
    }

    private void TrustSender_Click(object sender, RoutedEventArgs e)
    {
        if (_shown is null || string.IsNullOrEmpty(_shown.Row.FromAddress)) return;
        AppServices.Settings.TrustedSenders.Add(_shown.Row.FromAddress);
        AppServices.Settings.Save();
        ShowImages_Click(sender, e);
    }

    // -------------------------------------------------------------- actions

    private void Respond(ComposeMode mode)
    {
        if (MessageList.SelectedItem is not MessageItem item) return;
        // Reply to what's on screen (in a conversation that may not be the newest message).
        var target = _shown is not null && item.Rows.Concat(_conversation.Select(c => c.Row)).Any(r => r.LocationId == _shown.LocationId)
            ? _shown.Row : item.Row;
        var mime = _shown?.LocationId == target.LocationId && _shownMime is not null ? _shownMime : AppServices.Actions.LoadMessage(target);
        ComposeWindow.Respond(mode, target, mime).Show();
    }

    private async void ToggleSelected(MailFlags flag)
    {
        var items = Selected();
        if (items.Count == 0) return;
        var on = flag == MailFlags.Seen ? items.Any(i => i.IsUnread) : items.Any(i => !i.IsFlagged);
        await SetFlagsAsync(items, flag, on);
    }

    private Task SetFlagsAsync(List<MessageItem> items, MailFlags flag, bool on) =>
        SetRowFlagsAsync(items.SelectMany(i => i.Rows).ToList(), flag, on);

    private async Task SetRowFlagsAsync(List<MessageRow> rows, MailFlags flag, bool on)
    {
        // Local first, so the list updates at once.
        foreach (var r in rows) r.Flags = on ? r.Flags | flag : r.Flags & ~flag;
        var ids = rows.Select(r => r.Id).ToHashSet();
        foreach (var m in _messages.Concat(_conversation).Where(m => m.Rows.Any(r => ids.Contains(r.Id))))
        {
            foreach (var r in m.Rows.Where(r => ids.Contains(r.Id))) r.Flags = on ? r.Flags | flag : r.Flags & ~flag;
            m.RaiseFlags();
        }
        RefreshCounts();
        await RunAsync("Updating", () => AppServices.Actions.SetFlagsAsync(rows, flag, on));
    }

    private void DeleteSelected() => DeleteItems(Selected());

    private async void DeleteItems(List<MessageItem> items)
    {
        if (items.Count == 0) return;
        RemoveFromList(items);
        var rows = items.SelectMany(i => i.Rows).ToList();
        // From Trash it goes for good: no Undo to offer.
        await RunUndoableAsync($"Deleting {Messages(rows.Count)}", $"Deleted {Messages(rows.Count)}", () => AppServices.Actions.DeleteAsync(rows),
            canUndo: rows.Any(r => r.FolderRole != FolderRoles.Trash));
        RefreshAll();
    }

    private void MoveSelected(FolderInfo dest) => MoveItems(Selected(), dest);

    private async void MoveItems(List<MessageItem> items, FolderInfo dest)
    {
        if (items.Count == 0) return;
        foreach (var i in items) _messages.Remove(i);
        if (_shown is not null && items.Any(i => i.Rows.Any(r => r.LocationId == _shown.LocationId))) ClearReader();
        var rows = items.SelectMany(i => i.Rows).ToList();
        await RunUndoableAsync($"Moving to {dest.Name}", $"Moved {Messages(rows.Count)} to {dest.Name}", () => AppServices.Actions.MoveAsync(rows, dest));
        AppServices.Sync.SyncNow(dest.AccountId, dest.Path);
        RefreshAll();
    }

    private async Task RunAsync(string what, Func<Task> action)
    {
        var busy = what + "…";
        StatusText.Text = busy;
        try
        {
            await Task.Run(action);
            if (StatusText.Text == busy) StatusText.Text = ""; // something newer to say stays
        }
        catch (Exception ex)
        {
            Log.Error(what, ex);
            StatusText.Text = $"{what} failed: {ex.Message}";
            RefreshAll(); // put the list back to what the index says
        }
    }

    private void MessageList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        FillSnoozeMenu();
        MoveMenu.Items.Clear();
        var items = Selected();
        var accountIds = items.Select(i => i.Row.AccountId).Distinct().ToList();
        if (accountIds.Count != 1) { MoveMenu.IsEnabled = false; return; }
        MoveMenu.IsEnabled = true;
        foreach (var f in AppServices.Index.GetFolders(accountIds[0]).Where(f => f.Selectable && f.Role is not FolderRoles.All and not FolderRoles.Important)
                     .OrderBy(f => FolderRoles.Rank(f.Role)).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
        {
            var mi = new MenuItem { Header = f.Role == FolderRoles.Inbox ? "Inbox" : f.Path.Replace("INBOX" + f.Delimiter, "Inbox" + f.Delimiter) };
            mi.Click += (_, _) => MoveSelected(f);
            MoveMenu.Items.Add(mi);
        }
    }

    private void SaveEml_Click(object sender, RoutedEventArgs e)
    {
        if (MessageList.SelectedItem is not MessageItem item) return;
        var row = _shown?.Row ?? item.Row;
        var name = string.Concat((row.Subject.Length > 0 ? row.Subject : "message").Split(Path.GetInvalidFileNameChars()));
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = (name.Length > 80 ? name[..80] : name) + ".eml", Filter = "Email (*.eml)|*.eml" };
        if (dlg.ShowDialog(this) == true) File.Copy(AppServices.Blobs.PathFor(row.Blob), dlg.FileName, true);
    }

    private void AddSenderToContacts_Click(object sender, RoutedEventArgs e)
    {
        if (MessageList.SelectedItem is not MessageItem item || string.IsNullOrEmpty(item.Row.FromAddress)) return;
        if (AppServices.Index.FindContactByEmail(item.Row.FromAddress) is not null)
        {
            StatusText.Text = $"{item.Row.FromAddress} is already in your contacts";
            return;
        }
        AppServices.Index.SaveContact(new Contact
        {
            Book = "Personal",
            DisplayName = item.Row.FromName,
            Emails = { item.Row.FromAddress },
        });
        StatusText.Text = $"Added {item.From} to contacts";
        ContactsEdited();
        ContactsWindow.RefreshIfOpen();
    }

    // ---------------------------------------------------------------- search

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { SearchBox.Text = ""; MessageList.Focus(); }
        else if (e.Key == Key.Enter) { _searchTimer.Stop(); LoadMessages(); }
    }

    // ------------------------------------------------------- status & tray

    private void OnStatus(AccountStatus s)
    {
        _statuses[s.AccountId] = s;
        var node = _roots.FirstOrDefault(r => r.AccountId == s.AccountId && r.Kind == FolderNodeKind.Account);
        if (node is not null) { node.Status = s.Text; node.StatusIsError = s.Error; }
        var busy = _statuses.Values.Where(v => v.Busy).ToList();
        if (busy.Count > 0)
        {
            StatusText.Text = string.Join("   ", busy.Select(b => $"{AppServices.Accounts.Get(b.AccountId)}: {b.Text}"));
            _syncStatusShown = true;
        }
        else if (_syncStatusShown)
        {
            // Sync progress is finished; the per-account result stays under the account in the folder list.
            StatusText.Text = "";
            _syncStatusShown = false;
        }
    }

    private void OnNewMail(AccountConfig account, IReadOnlyList<long> locationIds)
    {
        RefreshAll();
        var rows = locationIds.Select(AppServices.Index.GetRowByLocation).Where(r => r is not null && !r.Flags.HasFlag(MailFlags.Seen)).ToList();
        // Mail of yours that came back gets its own pop-up; the ordinary one would only say "Mail Delivery System".
        if (AnnounceBounces(account, rows.OfType<MessageRow>().ToList()).Count > 0) return;
        if (!AppServices.Settings.NotifyNewMail || _tray is null) return;
        if (IsActive && WindowState != WindowState.Minimized) return;
        // Only people you know: in your contacts, or someone you've written to.
        if (AppServices.Settings.NotifyOnlyContacts) rows = rows.Where(r => AppServices.Index.IsContact(r!.FromAddress)).ToList();
        if (rows.Count == 0) return;
        var first = rows.OrderByDescending(r => r!.Date).First()!;
        var from = string.IsNullOrWhiteSpace(first.FromName) ? first.FromAddress : first.FromName;
        // Clicking opens the message (one) or the folder they landed in (several).
        _notified = (first.FolderId, rows.Count == 1 ? first.LocationId : null);
        ShowTip(5000,
            rows.Count == 1 ? $"{from}" : $"{rows.Count} new messages · {account}",
            rows.Count == 1 ? Nonblank(first.Subject, "(no subject)") : string.Join("\n", rows.Take(4).Select(r => $"{(string.IsNullOrWhiteSpace(r!.FromName) ? r.FromAddress : r.FromName)}: {r.Subject}")),
            WinForms.ToolTipIcon.None);
    }

    private static string Nonblank(string? s, string fallback) => string.IsNullOrWhiteSpace(s) ? fallback : s;

    private void OpenNotified()
    {
        var target = _notified;
        _notified = null;
        RestoreFromTray();
        if (target is { } t) Dispatcher.BeginInvoke(() => GoTo(t.FolderId, t.LocationId), DispatcherPriority.Background);
    }

    /// <summary>Shows a folder (staying in All inboxes if that's where you are) and selects a message in it.</summary>
    private void GoTo(long folderId, long? locationId)
    {
        var folder = AppServices.Index.GetFolder(folderId);
        if (folder is null) return;
        var stay = _currentNode?.Kind == FolderNodeKind.Unified && folder.Role == FolderRoles.Inbox && SearchBox.Text.Length == 0;
        if (!stay)
        {
            var node = _roots.SelectMany(r => r.SelfAndDescendants()).FirstOrDefault(n => n.FolderId == folderId);
            if (node is null) return;
            foreach (var parent in _roots.SelectMany(r => r.SelfAndDescendants()).Where(p => p.SelfAndDescendants().Skip(1).Contains(node)))
                parent.IsExpanded = true;
            if (SearchBox.Text.Length > 0) { SearchBox.Text = ""; _searchTimer.Stop(); }
            if (node != _currentNode) _sticky.Clear();
            _currentNode = node;
            node.IsSelected = true;
        }
        if (locationId is long loc) _sticky.Add(loc);
        LoadMessages(keepSelection: true);
        var item = locationId is long l ? _messages.FirstOrDefault(m => m.Rows.Any(r => r.LocationId == l)) : null;
        if (item is null) return;
        MessageList.SelectedItems.Clear();
        MessageList.SelectedItem = item;
        MessageList.ScrollIntoView(item);
        MessageList.Focus();
    }

    private void SetupTray()
    {
        try
        {
            var iconStream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/saddlebag.ico"))?.Stream;
            var px = WinForms.SystemInformation.SmallIconSize;
            _trayIcon = iconStream is null ? null : new System.Drawing.Icon(iconStream, px);
            _trayIconUnread = _trayIcon is null ? null : WithDot(_trayIcon, px);
            _tray = new WinForms.NotifyIcon
            {
                Icon = _trayIcon,
                Text = "Saddlebag",
                Visible = true,
            };
            _tray.DoubleClick += (_, _) => RestoreFromTray();
            _tray.BalloonTipClicked += (_, _) => Dispatcher.BeginInvoke(() =>
            {
                var act = _tipAction;
                _tipAction = null;
                if (act is not null) act(); else OpenNotified();
            });
            _tray.BalloonTipClosed += (_, _) => { _notified = null; _tipAction = null; };
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("Open Saddlebag", null, (_, _) => RestoreFromTray());
            menu.Items.Add("Get mail", null, (_, _) => AppServices.Sync.SyncNow());
            menu.Items.Add("Write…", null, (_, _) => Dispatcher.Invoke(() => ComposeWindow.New(CurrentAccount()).Show()));
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("About Saddlebag", null, (_, _) => Dispatcher.Invoke(() => { RestoreFromTray(); AboutWindow.ShowFor(this); }));
            menu.Items.Add("Exit", null, (_, _) => Dispatcher.Invoke(ExitApp));
            _tray.ContextMenuStrip = menu;
        }
        catch (Exception ex)
        {
            Log.Error("Tray icon", ex);
        }
    }

    /// <summary>The app icon with an accent dot in the corner: there's unread mail.</summary>
    private static System.Drawing.Icon WithDot(System.Drawing.Icon icon, System.Drawing.Size px)
    {
        using var bmp = new System.Drawing.Bitmap(px.Width, px.Height);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.DrawIcon(icon, new System.Drawing.Rectangle(0, 0, px.Width, px.Height));
            var d = (int)Math.Round(px.Width * 0.5);
            var rect = new System.Drawing.Rectangle(px.Width - d, px.Height - d, d - 1, d - 1);
            using var ring = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(32, 32, 32));
            using var dot = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(0xD0, 0x8A, 0x4E));
            g.FillEllipse(ring, rect.X - 1, rect.Y - 1, rect.Width + 2, rect.Height + 2);
            g.FillEllipse(dot, rect);
        }
        // Clone so the handle-backed icon owns its own copy.
        var h = bmp.GetHicon();
        using var temp = System.Drawing.Icon.FromHandle(h);
        var result = (System.Drawing.Icon)temp.Clone();
        DestroyIcon(h);
        return result;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    public void BringToFront() => RestoreFromTray();

    private void RestoreFromTray() => Dispatcher.Invoke(() =>
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = AppServices.Settings.WindowMaximized ? WindowState.Maximized : WindowState.Normal;
        Activate();
    });

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized) AppServices.Settings.WindowMaximized = WindowState == WindowState.Maximized;
    }

    private bool _exiting;

    /// <summary>Really quit (tray Exit, installer, Windows signing out), not just hide to the tray.</summary>
    public void ExitApp()
    {
        if (FlushPendingSendsBeforeExit()) return; // comes back here when they're sent
        _exiting = true;
        Close();
    }

    /// <summary>Close button with "keep running in the tray" on: hide instead, and say where it went (once).</summary>
    private void HideToTray()
    {
        SaveWindowState();
        Hide();
        if (!AppServices.Settings.TrayHintShown && _tray is not null)
        {
            AppServices.Settings.TrayHintShown = true;
            AppServices.Settings.Save();
            ShowTip(8000, "Saddlebag is still running",
                "It keeps checking mail here in the tray. Right-click the icon and choose Exit to quit.", WinForms.ToolTipIcon.None);
        }
    }

    // ---------------------------------------------------------- window state

    private void RestoreWindowBounds()
    {
        var s = AppServices.Settings;
        Width = s.WindowWidth;
        Height = s.WindowHeight;
        if (!double.IsNaN(s.WindowLeft) && !double.IsNaN(s.WindowTop) &&
            s.WindowLeft < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
            s.WindowTop < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = s.WindowLeft;
            Top = s.WindowTop;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
        FolderColumn.Width = new GridLength(s.FolderPaneWidth);

        foreach (var (col, key) in _columnKeys)
            if (key != "Subject" && s.ColumnWidths.TryGetValue(key, out var w) && w >= 20) col.Width = w;
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_exiting && AppServices.Settings.CloseToTray && _tray is not null)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        SaveWindowState();
        foreach (var w in Application.Current.Windows.OfType<Window>().Where(w => w != this).ToList()) w.Close();
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); }
    }

    private void SaveWindowState()
    {
        var s = AppServices.Settings;
        if (WindowState == WindowState.Normal)
        {
            s.WindowLeft = Left; s.WindowTop = Top; s.WindowWidth = Width; s.WindowHeight = Height;
        }
        s.WindowMaximized = WindowState == WindowState.Maximized;
        s.FolderPaneWidth = FolderColumn.ActualWidth;
        SaveContentSize();
        CaptureColumnOrder();
        foreach (var (col, key) in _columnKeys) if (col.ActualWidth > 0) s.ColumnWidths[key] = col.ActualWidth;
        s.Save();
    }

    private void Contacts_Click(object sender, RoutedEventArgs e) => ContactsWindow.ShowSingle(this);

    private void Accounts_Click(object sender, RoutedEventArgs e) => new AccountsWindow { Owner = this }.ShowDialog();
}
