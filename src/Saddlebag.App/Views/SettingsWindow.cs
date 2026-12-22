using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Saddlebag.Core;
using Saddlebag.Core.Accounts;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>App-wide preferences. Every change applies (and is saved) straight away.</summary>
public sealed class SettingsWindow : Window
{
    private readonly MainWindow _main;
    private readonly ListBox _trusted = new() { Height = 130, Margin = new Thickness(0, 4, 0, 6) };

    private readonly ListBox _templates = new() { Height = 130, Margin = new Thickness(0, 4, 0, 6), SelectionMode = SelectionMode.Single };
    private readonly Dictionary<string, FrameworkElement> _sections = new();

    /// <param name="section">Scroll to this part, e.g. "templates".</param>
    public static void ShowFor(MainWindow owner, string? section = null)
    {
        // One at a time: bring an open one forward instead of stacking copies.
        var w = owner.OwnedWindows.OfType<SettingsWindow>().FirstOrDefault();
        if (w is null) { w = new SettingsWindow(owner) { Owner = owner }; w.Show(); }
        else w.Activate();
        if (section is not null && w._sections.TryGetValue(section, out var el))
        {
            w.ShowPageOf(el);
            w.Dispatcher.BeginInvoke(() => el.BringIntoView(new Rect(0, 0, 1, 400)), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private SettingsWindow(MainWindow main)
    {
        _main = main;
        Title = "Settings";
        Icon = main.Icon;
        Width = 780; Height = 640; MinWidth = 600; MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var s = AppServices.Settings;

        var body = new StackPanel { Margin = new Thickness(20, 6, 20, 20) };

        // ---- appearance
        body.Children.Add(Header("Appearance"));
        body.Children.Add(Note("Look:"));
        var theme = new ComboBox { Width = 340, HorizontalAlignment = HorizontalAlignment.Left, DisplayMemberPath = "Name" };
        foreach (var t in Themes.All) theme.Items.Add(t);
        theme.SelectedItem = Themes.All.FirstOrDefault(t => t.Key == s.Theme) ?? Themes.All[0];
        body.Children.Add(theme);
        var accentNote = Note("Accent colour (unread dots, buttons, toggles):");
        var accent = new ComboBox { Width = 340, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var a in Themes.Accents) accent.Items.Add(a.Name);
        accent.SelectedIndex = Math.Max(0, Array.FindIndex(Themes.Accents, a => a.Key == s.Accent));
        body.Children.Add(accentNote);
        body.Children.Add(accent);
        var restartRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        var restart = new Button { Content = "Restart now", Padding = new Thickness(12, 4, 12, 4) };
        restart.SetResourceReference(StyleProperty, "AccentButtonStyle");
        restart.Click += (_, _) => _main.Restart();
        restartRow.Children.Add(restart);
        restartRow.Children.Add(new TextBlock { Text = "The new look shows after a restart.", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) });
        body.Children.Add(restartRow);
        void Refresh()
        {
            var pick = (ThemeDef)theme.SelectedItem;
            var showAccent = pick.AccentChoice ? Visibility.Visible : Visibility.Collapsed;
            accentNote.Visibility = accent.Visibility = showAccent;
            var accentKey = Themes.Accents[Math.Max(0, accent.SelectedIndex)].Key;
            // Restart needed when this differs from what's on screen.
            var changed = s.Theme != Themes.StartedTheme || (pick.AccentChoice && accentKey != Themes.StartedAccent);
            restartRow.Visibility = changed ? Visibility.Visible : Visibility.Collapsed;
        }
        theme.SelectionChanged += (_, _) => { s.Theme = ((ThemeDef)theme.SelectedItem).Key; s.Save(); Refresh(); };
        accent.SelectionChanged += (_, _) => { s.Accent = Themes.Accents[Math.Max(0, accent.SelectedIndex)].Key; s.Save(); Refresh(); };
        Refresh();

        // ---- layout
        body.Children.Add(Header("Layout"));
        body.Children.Add(Note("Where the open message is shown:"));
        var below = new RadioButton { Content = "Below the message list", GroupName = "reader", IsChecked = s.ReaderBelow, Margin = new Thickness(0, 2, 0, 2) };
        var right = new RadioButton { Content = "On the right, beside the list", GroupName = "reader", IsChecked = !s.ReaderBelow, Margin = new Thickness(0, 2, 0, 8) };
        below.Checked += (_, _) => _main.SetReaderBelow(true);
        right.Checked += (_, _) => _main.SetReaderBelow(false);
        body.Children.Add(below);
        body.Children.Add(right);
        body.Children.Add(Note("Message list:"));
        foreach (var (key, label) in MainWindow.ListStyles)
        {
            var rb = new RadioButton { Content = label, GroupName = "list", IsChecked = s.ListStyle == key, Margin = new Thickness(0, 2, 0, 2) };
            rb.Checked += (_, _) => _main.SetListStyle(key);
            body.Children.Add(rb);
        }
        body.Children.Add(new Border { Height = 8 });
        body.Children.Add(Check("Group messages into conversations", s.GroupConversations, v => _main.SetConversations(v)));
        body.Children.Add(Check("Show only unread mail (messages you open stay listed)", s.UnreadOnly, v => _main.SetUnreadOnly(v)));
        body.Children.Add(Note("Columns: right-click the list's column headings to add, remove or reorder them. Drag a heading's edge to resize it."));

        // ---- reading
        body.Children.Add(Header("Reading"));
        body.Children.Add(Check("Show images embedded in emails", s.ShowImages, v => _main.SetShowImages(v)));
        body.Children.Add(Note("Images from the internet stay blocked (they can tell the sender you opened the mail), except from these senders:"));
        FillTrusted();
        body.Children.Add(_trusted);
        var remove = new Button { Content = "Stop loading their images", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 4, 12, 4) };
        remove.Click += (_, _) => RemoveTrusted();
        _trusted.SelectionChanged += (_, _) => remove.IsEnabled = _trusted.SelectedItems.Count > 0;
        remove.IsEnabled = false;
        body.Children.Add(remove);

        // ---- sending
        body.Children.Add(Header("Sending"));
        var undo = new ComboBox { Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
        int[] delays = [0, 5, 10, 20, 30];
        foreach (var d in delays) undo.Items.Add(d == 0 ? "Off: send straight away" : $"{d} seconds");
        undo.SelectedIndex = Math.Max(0, Array.IndexOf(delays, s.UndoSendSeconds));
        undo.SelectionChanged += (_, _) => { s.UndoSendSeconds = delays[Math.Max(0, undo.SelectedIndex)]; s.Save(); };
        body.Children.Add(Note("Undo send: after you press Send, the message waits this long with an Undo button in the main window's status bar."));
        body.Children.Add(undo);
        body.Children.Add(new Border { Height = 8 });
        body.Children.Add(Check("Check spelling while writing", s.SpellCheck, v => { s.SpellCheck = v; s.Save(); }));
        body.Children.Add(Note("Mistakes get a red underline; right-click one for suggestions. Uses Windows' own dictionaries (English (UK) here). Applies to messages you start after changing it."));
        body.Children.Add(Note("Send later: the arrow next to Send in a new message. Waiting messages show in the main window's status bar; Saddlebag has to be running when they're due (the tray is fine), otherwise they go when it next starts."));

        // ---- templates
        var templatesHeader = Header("Ready-made replies (templates)");
        _sections["templates"] = templatesHeader;
        body.Children.Add(templatesHeader);
        body.Children.Add(Note("Text you use often. To make one, write it in a new message and use Templates > Save what I've written. To use one, Templates in any message puts it in where the cursor is."));
        FillTemplates();
        body.Children.Add(_templates);
        var tplButtons = new StackPanel { Orientation = Orientation.Horizontal };
        var rename = new Button { Content = "Rename…", Padding = new Thickness(12, 4, 12, 4), IsEnabled = false };
        var delete = new Button { Content = "Delete", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
        _templates.SelectionChanged += (_, _) => rename.IsEnabled = delete.IsEnabled = _templates.SelectedItem is ListBoxItem { Tag: ReplyTemplate };
        rename.Click += (_, _) =>
        {
            if (_templates.SelectedItem is not ListBoxItem { Tag: ReplyTemplate t }) return;
            var name = InputDialog.Ask(this, "Rename template", "New name:", t.Name);
            if (string.IsNullOrWhiteSpace(name)) return;
            t.Name = name.Trim();
            s.Save();
            FillTemplates();
        };
        delete.Click += (_, _) =>
        {
            if (_templates.SelectedItem is not ListBoxItem { Tag: ReplyTemplate t }) return;
            if (MessageBox.Show(this, $"Delete the template \"{t.Name}\"?", "Saddlebag", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            s.Templates.Remove(t);
            s.Save();
            FillTemplates();
        };
        tplButtons.Children.Add(rename);
        tplButtons.Children.Add(delete);
        body.Children.Add(tplButtons);

        // ---- default mail app
        body.Children.Add(Header("Default mail app"));
        body.Children.Add(Note("Make Saddlebag the program that opens when you click an email address on a website or in another program, " +
                               "and when you double-click a saved email (.eml). Windows only lets you choose this yourself, in its own Settings: " +
                               "find Saddlebag there and pick it for MAILTO and .eml."));
        var defaultState = new TextBlock { Margin = new Thickness(0, 2, 0, 8), TextWrapping = TextWrapping.Wrap };
        void ShowDefaultState()
        {
            var (link, file) = DefaultMailApp.State();
            defaultState.Text = $"Email links: {(link ? "Saddlebag" : "another program")}.   Saved emails (.eml): {(file ? "Saddlebag" : "another program")}.";
            defaultState.SetResourceReference(TextBlock.ForegroundProperty, link && file ? "GoodBrush" : "DimTextBrush");
        }
        ShowDefaultState();
        Activated += (_, _) => ShowDefaultState(); // back from Windows Settings
        body.Children.Add(defaultState);
        if (DefaultMailApp.Registered)
        {
            var choose = new Button { Content = "Choose in Windows Settings…", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 4, 12, 4) };
            choose.Click += (_, _) => DefaultMailApp.OpenWindowsSettings();
            body.Children.Add(choose);
        }
        else body.Children.Add(Note("This copy isn't installed, so Windows doesn't know about it. Install Saddlebag from its installer to offer it as your mail app."));

        // ---- notifications and startup
        body.Children.Add(Header("Notifications and startup"));
        var onlyKnown = Check("…but only from people I know (my contacts, and anyone I've written to)", s.NotifyOnlyContacts,
            v => { s.NotifyOnlyContacts = v; s.Save(); });
        onlyKnown.Margin = new Thickness(24, 0, 0, 4);
        onlyKnown.IsEnabled = s.NotifyNewMail;
        body.Children.Add(Check("Pop up a note when new mail arrives", s.NotifyNewMail, v => { s.NotifyNewMail = v; onlyKnown.IsEnabled = v; s.Save(); }));
        body.Children.Add(onlyKnown);
        body.Children.Add(Check("Closing the window keeps Saddlebag running in the tray (still checks mail)", s.CloseToTray, v => { s.CloseToTray = v; s.Save(); }));
        body.Children.Add(Note("To quit completely, right-click the tray icon and choose Exit. Minimise always keeps it on the taskbar."));
        body.Children.Add(Check("Start with Windows (in the tray)", StartupRegistration.IsEnabled, StartupRegistration.Set));

        AddContactsSync(body);

        // ---- backup
        var backupHeader = Header("Backup");
        _sections["backup"] = backupHeader;
        body.Children.Add(backupHeader);
        body.Children.Add(Check("Back up every day", s.BackupEnabled, v => { s.BackupEnabled = v; s.Save(); }));
        body.Children.Add(Note("Accounts (without passwords), settings, templates, rules and contacts: what exists only on this PC. " +
                               "Mail isn't in it; it stays on your mail servers. The last " + Backup.Keep + " backups are kept, in a folder named after this PC."));
        var backupFolder = new TextBox { Text = s.BackupFolder, VerticalContentAlignment = VerticalAlignment.Center };
        backupFolder.LostFocus += (_, _) =>
        {
            var v = backupFolder.Text.Trim();
            if (v.Length == 0) backupFolder.Text = v = Backup.DefaultFolder;
            if (v != s.BackupFolder) { s.BackupFolder = v; s.Save(); }
        };
        var openBackups = new Button { Content = "Open folder", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(10, 0, 0, 0) };
        openBackups.Click += (_, _) =>
        {
            var dir = Backup.FolderFor(s.BackupFolder);
            try { Process.Start(new ProcessStartInfo(System.IO.Directory.Exists(dir) ? dir : s.BackupFolder) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(this, $"Couldn't open {dir}: {ex.Message}", "Backup", MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        var folderRow = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        DockPanel.SetDock(openBackups, Dock.Right);
        folderRow.Children.Add(openBackups);
        folderRow.Children.Add(backupFolder);
        body.Children.Add(folderRow);
        var backupState = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        void ShowBackupState()
        {
            backupState.Text = (s.LastBackup is { } at ? $"Last backup: {at:ddd d MMM yyyy, HH:mm}." : "No backup yet.") +
                               (s.LastBackupError is { } err ? $"  The last try failed: {err}" : "");
            backupState.SetResourceReference(TextBlock.ForegroundProperty, s.LastBackupError is null ? "DimTextBrush" : "CautionBrush");
        }
        ShowBackupState();
        var backupNow = new Button { Content = "Back up now", Padding = new Thickness(12, 4, 12, 4) };
        backupNow.Click += async (_, _) =>
        {
            backupNow.IsEnabled = false;
            backupState.Text = "Backing up…";
            await _main.RunBackupAsync();
            ShowBackupState();
            backupNow.IsEnabled = true;
        };
        var restore = new Button { Content = "Restore…", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0) };
        restore.Click += async (_, _) => await RestoreAsync(ShowBackupState);
        body.Children.Add(backupState);
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), Children = { backupNow, restore } });

        // ---- advanced
        body.Children.Add(Header("Advanced"));
        body.Children.Add(Check("Use the graphics card to draw Saddlebag's windows", s.HardwareRendering, v => { s.HardwareRendering = v; s.Save(); }));
        body.Children.Add(Note("Takes effect the next time Saddlebag starts. Leave it off if windows come up blank after the PC wakes from sleep. Emails are always drawn by the separate message viewer either way."));
        body.Children.Add(Note("Mail, accounts and settings on this PC are kept in:"));
        var folder = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        var open = new Button { Content = "Open folder", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(10, 0, 0, 0) };
        open.Click += (_, _) => Process.Start(new ProcessStartInfo(AppPaths.DataRoot) { UseShellExecute = true });
        DockPanel.SetDock(open, Dock.Right);
        folder.Children.Add(open);
        folder.Children.Add(new TextBox { Text = AppPaths.DataRoot, IsReadOnly = true, VerticalContentAlignment = VerticalAlignment.Center });
        body.Children.Add(folder);

        // ---- about
        body.Children.Add(Header("About"));
        body.Children.Add(new TextBox
        {
            Text = AppInfo.Describe(), IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            Padding = new Thickness(0), ToolTip = "Version = the date and time this copy was built. Select to copy.",
        });
        var about = new Button { Content = "About Saddlebag…", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 4, 0, 4) };
        about.Click += (_, _) => AboutWindow.ShowFor(_main);
        body.Children.Add(about);
        if (Updater.Enabled)
        {
            body.Children.Add(Note($"Updates come from {Updater.ReleasesPage}. Saddlebag checks soon after it starts, every hour, and when you switch back to it, " +
                                   "and only installs a download that carries the project's signature."));
            var check = new Button { Content = "Check for updates now", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 4, 0, 0) };
            var result = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
            Button? go = null;
            check.Click += async (_, _) =>
            {
                check.IsEnabled = false;
                // Checking again replaces the last answer's button instead of adding another.
                if (go is not null) { ((StackPanel)result.Parent).Children.Remove(go); go = null; }
                result.Text = "Checking…";
                var found = await _main.CheckForUpdateAsync();
                result.Text = found is null ? "You have the newest version (or GitHub can't be reached right now)." : $"Version {found.Version} is available.";
                if (found is not null)
                {
                    go = new Button { Content = $"Update to {found.Version} and restart", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
                    go.SetResourceReference(StyleProperty, "AccentButtonStyle");
                    go.Click += async (s, _) =>
                    {
                        // Downloading takes a while: one click is enough.
                        ((Button)s).IsEnabled = false;
                        check.IsEnabled = false;
                        ((Button)s).Content = "Updating…";
                        await _main.InstallUpdateAsync();
                        // Still here: it didn't go ahead (the reason is in the status bar).
                        ((Button)s).IsEnabled = true;
                        check.IsEnabled = true;
                        ((Button)s).Content = $"Update to {found.Version} and restart";
                    };
                    ((StackPanel)result.Parent).Children.Add(go);
                }
                check.IsEnabled = true;
            };
            body.Children.Add(check);
            body.Children.Add(result);
        }
        else body.Children.Add(Note($"This copy isn't the installed one (it's run from where it was built), so it doesn't update itself. The installer is at {Updater.ReleasesPage}."));

        Content = BuildPages(body);
    }

    // ------------------------------------------------------------------ pages

    /// <summary>Which page each section (by its heading) goes on, in the order the pages are listed.</summary>
    private static readonly (string Page, string[] Sections)[] PageLayout =
    [
        ("Appearance", ["Appearance", "Layout"]),
        ("Reading", ["Reading"]),
        ("Writing", ["Sending", "Ready-made replies (templates)"]),
        ("Default mail app", ["Default mail app"]),
        ("Notifications", ["Notifications and startup"]),
        ("Contacts", ["Contacts sync"]),
        ("Backup", ["Backup"]),
        ("Updates and about", ["About"]),
        ("Advanced", ["Advanced"]),
    ];

    /// <summary>The page last looked at, so Settings opens where you left it (this session).</summary>
    private static string? _lastPage;

    private readonly ListBox _pageList = new() { Width = 180, BorderThickness = new Thickness(0), Margin = new Thickness(10, 12, 0, 12), Background = Brushes.Transparent };
    private readonly ScrollViewer _pageView = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Dictionary<string, StackPanel> _pages = new();

    /// <summary>
    /// Splits the settings, built as one long list, into pages at their headings: a list of pages on the left and
    /// the chosen one on the right, instead of one long scroll.
    /// </summary>
    private UIElement BuildPages(StackPanel all)
    {
        var items = all.Children.Cast<UIElement>().ToList();
        all.Children.Clear();
        StackPanel? page = null;
        foreach (var el in items)
        {
            if (el is TextBlock { Style: { } st } head && ReferenceEquals(st, Application.Current.FindResource("SectionHeader")))
            {
                var name = PageLayout.FirstOrDefault(p => p.Sections.Contains(head.Text)).Page ?? head.Text;
                if (!_pages.TryGetValue(name, out page))
                {
                    page = new StackPanel { Margin = new Thickness(20, 4, 24, 20) };
                    _pages[name] = page;
                    head.Margin = new Thickness(0, 12, 0, 8); // first heading of a page: no big gap above
                }
            }
            if (page is null) { page = new StackPanel { Margin = new Thickness(20, 4, 24, 20) }; _pages["General"] = page; }
            page.Children.Add(el);
        }

        foreach (var name in PageLayout.Select(p => p.Page).Concat(_pages.Keys).Distinct().Where(_pages.ContainsKey))
            _pageList.Items.Add(new ListBoxItem { Content = name, Tag = name, Padding = new Thickness(10, 6, 10, 6) });
        _pageList.SelectionChanged += (_, _) =>
        {
            if (_pageList.SelectedItem is not ListBoxItem { Tag: string name }) return;
            _lastPage = name;
            _pageView.Content = _pages[name];
            _pageView.ScrollToTop();
        };
        _pageList.SelectedItem = _pageList.Items.OfType<ListBoxItem>().FirstOrDefault(i => (string)i.Tag == _lastPage) ?? _pageList.Items[0];

        var divider = new Border { Width = 1, Margin = new Thickness(10, 0, 0, 0) };
        divider.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
        var root = new DockPanel();
        DockPanel.SetDock(_pageList, Dock.Left);
        DockPanel.SetDock(divider, Dock.Left);
        root.Children.Add(_pageList);
        root.Children.Add(divider);
        root.Children.Add(_pageView);
        return root;
    }

    /// <summary>Opens the page that holds <paramref name="el"/> (e.g. templates, when asked for from a message).</summary>
    private void ShowPageOf(FrameworkElement el)
    {
        var name = _pages.FirstOrDefault(p => p.Value.Children.Contains(el)).Key;
        if (name is not null) _pageList.SelectedItem = _pageList.Items.OfType<ListBoxItem>().First(i => (string)i.Tag == name);
    }

    /// <summary>Pick a backup, see what's in it, then put it back (a fresh backup of how things are now is made first).</summary>
    private async Task RestoreAsync(Action refresh)
    {
        var s = AppServices.Settings;
        var dir = Backup.FolderFor(s.BackupFolder);
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Saddlebag backup (*.zip)|*.zip", Title = "Restore from a backup" };
        if (System.IO.Directory.Exists(dir)) dlg.InitialDirectory = dir;
        if (dlg.ShowDialog(this) != true) return;

        Backup.Contents c;
        try { c = Backup.Inspect(dlg.FileName); }
        catch (Exception ex)
        {
            MessageBox.Show(this, "That doesn't look like a Saddlebag backup: " + ex.Message, "Restore", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var lines = new List<string>
        {
            $"Backup from {c.FromPc}, {c.Made:ddd d MMM yyyy, HH:mm}.",
            "",
            $"Contacts: {c.Contacts:N0}, of which {c.NewContacts:N0} aren't here yet and will be added. Nothing here is removed or changed.",
        };
        if (c.HasSettings) lines.Add("Settings, templates, saved searches and the moving-address checklist: replaced by the backup's.");
        if (c.AccountsAdded.Count > 0) lines.Add($"Accounts to add (enter their passwords afterwards): {string.Join(", ", c.AccountsAdded)}.");
        if (c.AccountsKnown.Count > 0) lines.Add($"Accounts already here, kept as they are: {string.Join(", ", c.AccountsKnown)}.");
        if (c.RuleFiles > 0) lines.Add($"Rules: {c.RuleFiles} account(s), replaced by the backup's.");
        lines.Add("");
        lines.Add("A backup of how things are now is made first. Settings, accounts and rules come back when Saddlebag restarts.");
        if (MessageBox.Show(this, string.Join("\n", lines), "Restore from this backup?", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        if (await _main.RunBackupAsync() is { } error &&
            MessageBox.Show(this, $"Couldn't back up how things are now ({error}). Restore anyway?", "Restore", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        refresh();

        int added;
        try { added = Backup.Restore(dlg.FileName); }
        catch (Exception ex)
        {
            Log.Error("Restore", ex);
            MessageBox.Show(this, "Couldn't restore: " + ex.Message, "Restore", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show(this, $"Added {added:N0} contacts. Restart now to put back the settings, accounts and rules?",
                "Restore", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            _main.Restart();
    }

    private void FillTemplates()
    {
        _templates.Items.Clear();
        foreach (var t in AppServices.Settings.Templates.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
        {
            var text = Core.Storage.MessageParser.HtmlToText(t.Html).Trim().ReplaceLineEndings(" ");
            _templates.Items.Add(new ListBoxItem { Content = $"{t.Name}   ·   {(text.Length > 70 ? text[..70] + "…" : text)}", Tag = t, ToolTip = text });
        }
        if (_templates.Items.Count == 0) _templates.Items.Add(new ListBoxItem { Content = "(none yet)", IsEnabled = false });
    }

    private void FillTrusted()
    {
        _trusted.Items.Clear();
        foreach (var a in AppServices.Settings.TrustedSenders.Order(StringComparer.OrdinalIgnoreCase)) _trusted.Items.Add(a);
        if (_trusted.Items.Count == 0) _trusted.Items.Add(new ListBoxItem { Content = "(none yet: use \"Always for this sender\" on a message)", IsEnabled = false });
        _trusted.SelectionMode = SelectionMode.Extended;
    }

    private void RemoveTrusted()
    {
        var gone = _trusted.SelectedItems.OfType<string>().ToList();
        if (gone.Count == 0) return;
        AppServices.Settings.TrustedSenders.RemoveAll(a => gone.Contains(a, StringComparer.OrdinalIgnoreCase));
        AppServices.Settings.Save();
        FillTrusted();
    }

    /// <summary>Settings > Contacts sync: which account's server, its address, and how the last sync went.</summary>
    private void AddContactsSync(StackPanel body)
    {
        var header = Header("Contacts sync");
        _sections["contacts"] = header;
        body.Children.Add(header);
        body.Children.Add(Note("Keeps these contacts in step with the address book on your mail server (CardDAV, as mailcow has), " +
                               "so a phone that syncs with the server has the same people. Changes go both ways; " +
                               "a contact changed in both places keeps the server's copy. Checks every half hour and soon after you change a contact."));

        var accounts = AppServices.Accounts.All.Where(a => a.Kind == AccountKind.Imap && a.Imap is not null).ToList();
        var chosen = accounts.FirstOrDefault(a => a.ContactsSync) ?? accounts.FirstOrDefault(a => !a.IsGmail) ?? accounts.FirstOrDefault();
        if (chosen is null) { body.Children.Add(Note("Add a mail account first.")); return; }

        var on = new CheckBox { Content = "Sync contacts with the server of", IsChecked = chosen.ContactsSync, VerticalAlignment = VerticalAlignment.Center };
        var account = new ComboBox { Width = 200, Margin = new Thickness(8, 0, 0, 0) };
        foreach (var a in accounts) account.Items.Add(a);
        account.SelectedItem = chosen;
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4), Children = { on, account } });

        static string Guess(AccountConfig a) => $"https://{a.Imap!.Host}/SOGo/dav/";
        body.Children.Add(Note("Server address (any address on the contacts server; mailcow: https://<mail server>/SOGo/dav/):"));
        var server = new TextBox { Text = chosen.ContactsServer ?? Guess(chosen), VerticalContentAlignment = VerticalAlignment.Center };
        body.Children.Add(server);
        body.Children.Add(Note("At home, connect to this address instead (optional; for a server whose name points to the outside of your router). " +
                               "The certificate is still checked against the name above:"));
        var connectTo = new TextBox { Text = chosen.ContactsConnectTo ?? "", Width = 200, HorizontalAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center };
        body.Children.Add(connectTo);

        var state = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        var syncNow = new Button { Content = "Sync now", Padding = new Thickness(12, 4, 12, 4) };
        var check = new Button { Content = "Check first (changes nothing)", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0) };
        var force = new Button { Content = "Go ahead anyway", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed,
                                 ToolTip = "Make the deletions the sync stopped at. Only if you meant to delete that many contacts." };
        body.Children.Add(state);
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), Children = { syncNow, check, force } });

        void ShowState(string? fresh = null)
        {
            var a = (AccountConfig)account.SelectedItem;
            string text;
            if (fresh is not null) text = fresh;
            else if (!a.ContactsSync) text = "Off.";
            else if (MainWindow.LastContactSync(a) is { } last) text = $"Last sync {last.At.LocalDateTime:ddd d MMM, HH:mm}: {last.What}";
            else text = "Not synced yet.";
            var bad = text.StartsWith("Didn't work") || text.StartsWith("Stopped") || text.Contains(": Didn't work") || text.Contains(": Stopped");
            state.Text = text;
            state.SetResourceReference(TextBlock.ForegroundProperty, bad ? "CautionBrush" : "DimTextBrush");
            force.Visibility = text.Contains("Stopped") && text.Contains("would delete") ? Visibility.Visible : Visibility.Collapsed;
            syncNow.IsEnabled = check.IsEnabled = a.ContactsSync;
        }

        // Every change is applied straight away, like the rest of Settings.
        void Apply()
        {
            var a = (AccountConfig)account.SelectedItem;
            var url = server.Text.Trim();
            if (url.Length > 0 && !url.Contains("://")) url = "https://" + url;
            if (url.Length > 0 && !Uri.TryCreate(url, UriKind.Absolute, out _)) { state.Text = "That server address doesn't look right."; return; }
            var via = connectTo.Text.Trim();
            var wantOn = on.IsChecked == true && url.Length > 0;
            foreach (var other in accounts.Where(o => o != a && o.ContactsSync)) { other.ContactsSync = false; AppServices.Accounts.Save(other); }
            var moved = !string.Equals(a.ContactsServer ?? "", url, StringComparison.OrdinalIgnoreCase);
            if (a.ContactsSync == wantOn && !moved && (a.ContactsConnectTo ?? "") == via) { ShowState(); return; }
            if (moved)
            {
                // A different server: start afresh there (matching people already on it) rather than
                // reading every contact as deleted from the old one.
                a.ContactsBook = null;
                foreach (var l in AppServices.Index.ContactLinks(a.Id)) AppServices.Index.DeleteContactLink(a.Id, l.Href);
            }
            a.ContactsServer = url.Length > 0 ? url : null;
            a.ContactsConnectTo = via.Length > 0 ? via : null;
            a.ContactsSync = wantOn;
            AppServices.Accounts.Save(a);
            ShowState();
        }
        on.Click += (_, _) => Apply();
        server.LostFocus += (_, _) => Apply();
        connectTo.LostFocus += (_, _) => Apply();
        account.SelectionChanged += (_, _) =>
        {
            var a = (AccountConfig)account.SelectedItem;
            server.Text = a.ContactsServer ?? Guess(a);
            connectTo.Text = a.ContactsConnectTo ?? "";
            on.IsChecked = a.ContactsSync;
            ShowState();
        };

        async Task Run(Button b, bool dry, bool allowDeletes)
        {
            Apply();
            syncNow.IsEnabled = check.IsEnabled = force.IsEnabled = false;
            state.Text = dry ? "Checking…" : "Syncing…";
            state.SetResourceReference(TextBlock.ForegroundProperty, "DimTextBrush");
            var what = await _main.RunContactSyncAsync(dry, allowDeletes);
            force.IsEnabled = true;
            ShowState(dry || what.StartsWith("A contacts sync") || what.StartsWith("Contacts sync is off") ? what : null);
        }
        syncNow.Click += async (_, _) => await Run(syncNow, false, false);
        check.Click += async (_, _) => await Run(check, true, false);
        force.Click += async (_, _) =>
        {
            if (MessageBox.Show(this, "Delete those contacts as the sync wanted to? This can't be undone (but there's the daily backup).",
                    "Contacts sync", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                await Run(force, false, true);
        };
        ShowState();
    }

    private static TextBlock Header(string text) => new() { Text = text, Style = (Style)Application.Current.FindResource("SectionHeader"), Margin = new Thickness(0, 18, 0, 8) };

    private static TextBlock Note(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 2, 0, 4),
        Foreground = (Brush)Application.Current.FindResource("DimTextBrush"),
    };

    private static CheckBox Check(string text, bool value, Action<bool> changed)
    {
        var c = new CheckBox { Content = text, IsChecked = value, Margin = new Thickness(0, 2, 0, 4) };
        c.Click += (_, _) => changed(c.IsChecked == true);
        return c;
    }
}
