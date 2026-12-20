using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Import;
using Saddlebag.Core.Rules;
using Saddlebag.Core.Storage;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>Inbox rules per account, with where they run (server via Sieve, or in Saddlebag).</summary>
public sealed class RulesWindow : Window
{
    private readonly ComboBox _account = new() { MinWidth = 260 };
    private readonly ComboBox _mode = new() { Width = 300 };
    private readonly TextBox _sieveAddress = new() { Width = 220 };
    private readonly TextBlock _where = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly ListBox _list = new() { MinHeight = 200 };
    private readonly TextBlock _result = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 520 };
    private readonly Button _save = new() { Content = "Save & apply", Padding = new Thickness(18, 5, 18, 5) };
    private AccountConfig? _acct;
    private RuleSet _set = new();
    private bool _dirty;
    private bool _loading;

    public static void ShowFor(Window owner, string? accountId = null, Rule? newRule = null)
    {
        var w = new RulesWindow { Owner = owner };
        if (accountId is not null) w.SelectAccount(accountId);
        w.Show();
        if (newRule is not null) w.Dispatcher.BeginInvoke(() => w.EditRule(newRule, isNew: true));
    }

    private RulesWindow()
    {
        Title = "Inbox rules";
        Icon = Application.Current.MainWindow?.Icon;
        Width = 980; Height = 720; MinWidth = 760; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _save.SetResourceReference(StyleProperty, "AccentButtonStyle");

        foreach (var a in AppServices.Accounts.All) _account.Items.Add(a);
        _mode.Items.Add("Automatic (on the server if it can)");
        _mode.Items.Add("On the server");
        _mode.Items.Add("In Saddlebag");
        _account.SelectionChanged += (_, _) => { if (ConfirmLeave()) LoadAccount(_account.SelectedItem as AccountConfig); };
        _mode.SelectionChanged += (_, _) => { if (!_loading) { _set.Mode = (RulesMode)_mode.SelectedIndex; _dirty = true; _ = DescribeWhereAsync(); } };
        _sieveAddress.TextChanged += (_, _) => { if (!_loading) { _set.SieveAddress = _sieveAddress.Text.Trim(); _dirty = true; AppServices.Rules.ForgetProbe(_acct?.Id ?? ""); } };
        _list.MouseDoubleClick += (_, _) => { if (_list.SelectedItem is ListBoxItem { Tag: Rule r }) EditRule(r, false); };
        _save.Click += async (_, _) => await SaveAsync();

        var check = Btn("Check", async () => await DescribeWhereAsync(probe: true));
        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        top.Children.Add(Row("Account", _account));
        top.Children.Add(Row("Rules run", _mode));
        var addr = new StackPanel { Orientation = Orientation.Horizontal };
        addr.Children.Add(_sieveAddress);
        addr.Children.Add(new TextBlock { Text = "  optional, e.g. 192.168.1.10 if the server is only reachable at home", VerticalAlignment = VerticalAlignment.Center, Foreground = Dim });
        top.Children.Add(Row("Rules server", addr));
        var whereRow = new DockPanel();
        DockPanel.SetDock(check, Dock.Right);
        whereRow.Children.Add(check);
        whereRow.Children.Add(_where);
        top.Children.Add(Row("", whereRow));

        var side = new StackPanel { Margin = new Thickness(10, 0, 0, 0), Width = 190 };
        side.Children.Add(Btn("New rule…", () => EditRule(new Rule { Name = "New rule", Conditions = { new RuleCondition() }, Actions = { new RuleAction() } }, true), stretch: true));
        side.Children.Add(Btn("Edit…", () => { if (Selected() is { } r) EditRule(r, false); }, stretch: true));
        side.Children.Add(Btn("Delete", DeleteSelected, stretch: true));
        side.Children.Add(Btn("Move up", () => MoveSelected(-1), stretch: true));
        side.Children.Add(Btn("Move down", () => MoveSelected(1), stretch: true));
        side.Children.Add(new Separator { Margin = new Thickness(0, 8, 0, 8) });
        side.Children.Add(Btn("Import from Thunderbird", ImportThunderbird, stretch: true));
        side.Children.Add(new TextBlock
        {
            Text = "Rules run top to bottom. A rule that moves a message stops the ones below it.",
            TextWrapping = TextWrapping.Wrap, Foreground = Dim, Margin = new Thickness(0, 10, 0, 0), FontSize = 12,
        });

        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(_save, Dock.Right);
        bottom.Children.Add(_save);
        bottom.Children.Add(_result);

        var middle = new DockPanel();
        DockPanel.SetDock(side, Dock.Right);
        middle.Children.Add(side);
        middle.Children.Add(_list);

        var root = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(middle);
        Content = root;

        Closing += (_, e) => { if (!ConfirmLeave()) e.Cancel = true; };
        if (_account.Items.Count > 0) _account.SelectedIndex = 0;
    }

    private static Brush Dim => (Brush)Application.Current.FindResource("DimTextBrush");

    private void SelectAccount(string id)
    {
        var a = _account.Items.OfType<AccountConfig>().FirstOrDefault(x => x.Id == id);
        if (a is not null) _account.SelectedItem = a;
    }

    private bool ConfirmLeave()
    {
        if (!_dirty || _acct is null) return true;
        var r = MessageBox.Show(this, $"Save the changes to {_acct}'s rules first?", "Inbox rules", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.Cancel) { if (_account.SelectedItem != _acct) _account.SelectedItem = _acct; return false; }
        if (r == MessageBoxResult.Yes) _ = SaveAsync();
        _dirty = false;
        return true;
    }

    private void LoadAccount(AccountConfig? a)
    {
        _acct = a;
        _loading = true;
        _set = a is null ? new RuleSet() : RuleSet.Load(a.Id);
        _mode.SelectedIndex = (int)_set.Mode;
        _sieveAddress.Text = _set.SieveAddress ?? "";
        var imap = a?.Kind == AccountKind.Imap;
        _mode.IsEnabled = _sieveAddress.IsEnabled = imap;
        _loading = false;
        _dirty = false;
        _result.Text = "";
        RefreshList();
        _ = DescribeWhereAsync();
    }

    private async Task DescribeWhereAsync(bool probe = false)
    {
        var a = _acct;
        if (a is null) return;
        if (a.Kind != AccountKind.Imap)
        {
            SetWhere("Runs in Saddlebag: on new mail as it arrives, while Saddlebag is open.", null);
            return;
        }
        if (_set.Mode == RulesMode.Client)
        {
            SetWhere("Runs in Saddlebag: on new mail as it arrives, only while Saddlebag is open.", null);
            if (!probe) return;
        }
        SetWhere("Checking the server…", null);
        try
        {
            if (probe) AppServices.Rules.ForgetProbe(a.Id);
            var info = await Task.Run(() => AppServices.Rules.ProbeAsync(a, _set, CancellationToken.None));
            if (_acct != a) return;
            if (_set.Mode == RulesMode.Client)
                SetWhere($"Runs in Saddlebag (you chose this). The server could run them: {info}", null);
            else
                SetWhere($"✓ Runs on the server: works even when your PC is off, and for your phone too. ({info})", true);
        }
        catch (Exception ex)
        {
            if (_acct != a) return;
            SetWhere(_set.Mode == RulesMode.Server
                ? $"✗ Can't reach the rules server: {ex.Message}"
                : $"Runs in Saddlebag: the server doesn't offer server-side rules here ({ex.Message}). They run on new mail while Saddlebag is open.",
                _set.Mode == RulesMode.Server ? false : null);
        }
    }

    private void SetWhere(string text, bool? good)
    {
        _where.Text = text;
        _where.Foreground = good switch
        {
            true => (Brush)Application.Current.Resources["GoodBrush"],
            false => (Brush)Application.Current.FindResource("ErrorBrush"),
            _ => Dim,
        };
    }

    private void RefreshList()
    {
        var sel = Selected();
        _list.Items.Clear();
        foreach (var r in _set.Rules)
        {
            var cb = new CheckBox { IsChecked = r.Enabled, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 8, 0) };
            cb.Click += (_, _) => { r.Enabled = cb.IsChecked == true; _dirty = true; };
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = r.Name, FontWeight = FontWeights.SemiBold });
            text.Children.Add(new TextBlock { Text = r.Summary, Foreground = Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            var dock = new DockPanel();
            DockPanel.SetDock(cb, Dock.Left);
            dock.Children.Add(cb);
            dock.Children.Add(text);
            _list.Items.Add(new ListBoxItem { Content = dock, Tag = r, Padding = new Thickness(6, 4, 6, 4) });
        }
        if (sel is not null) _list.SelectedItem = _list.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag == sel);
        if (_set.Rules.Count == 0)
            _list.Items.Add(new ListBoxItem { Content = "No rules yet. Click \"New rule…\", or right-click a message and choose \"Make a rule from this message\".", IsEnabled = false });
    }

    private Rule? Selected() => (_list.SelectedItem as ListBoxItem)?.Tag as Rule;

    public void EditRule(Rule rule, bool isNew)
    {
        if (_acct is null) return;
        var copy = System.Text.Json.JsonSerializer.Deserialize<Rule>(System.Text.Json.JsonSerializer.Serialize(rule))!;
        var editor = new RuleEditor(copy, AppServices.Index.GetFolders(_acct.Id).Where(f => f.Selectable).ToList()) { Owner = this };
        if (editor.ShowDialog() != true) return;
        if (isNew) _set.Rules.Add(copy);
        else _set.Rules[_set.Rules.IndexOf(rule)] = copy;
        _dirty = true;
        RefreshList();
        _list.SelectedItem = _list.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag == copy);
        _result.Text = "Not saved yet: press Save & apply.";
    }

    private void DeleteSelected()
    {
        if (Selected() is not { } r) return;
        if (MessageBox.Show(this, $"Delete the rule \"{r.Name}\"?", "Inbox rules", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _set.Rules.Remove(r);
        _dirty = true;
        RefreshList();
    }

    private void MoveSelected(int by)
    {
        if (Selected() is not { } r) return;
        var i = _set.Rules.IndexOf(r);
        var j = i + by;
        if (j < 0 || j >= _set.Rules.Count) return;
        (_set.Rules[i], _set.Rules[j]) = (_set.Rules[j], _set.Rules[i]);
        _dirty = true;
        RefreshList();
    }

    private void ImportThunderbird()
    {
        if (_acct?.Imap is null) { _result.Text = "Thunderbird rules can only be imported into an email (IMAP) account."; return; }
        var profile = ThunderbirdImporter.FindProfiles().FirstOrDefault();
        if (profile is null) { _result.Text = "No Thunderbird profile on this PC."; return; }
        var found = ThunderbirdFilters.Load(ThunderbirdFilters.FileFor(profile.Path, _acct.Imap.Host));
        var added = 0;
        foreach (var r in found.Where(r => !_set.Rules.Any(x => x.Name.Equals(r.Name, StringComparison.OrdinalIgnoreCase))))
        {
            _set.Rules.Add(r);
            added++;
        }
        _dirty |= added > 0;
        RefreshList();
        _result.Text = found.Count == 0 ? "Thunderbird has no filters for this account." : $"Imported {added} of {found.Count} Thunderbird filters. Press Save & apply.";
    }

    private async Task SaveAsync()
    {
        var a = _acct;
        if (a is null) return;
        _set.Save(a.Id);
        _dirty = false;
        _save.IsEnabled = false;
        _result.Text = "Saving…";
        try
        {
            var onServer = await Task.Run(() => AppServices.Rules.RunsOnServerAsync(a, _set, CancellationToken.None));
            if (!onServer)
            {
                if (a.Kind == AccountKind.Imap && _set.Mode == RulesMode.Client)
                    try { await Task.Run(() => AppServices.Rules.DeactivateServerAsync(a, _set, CancellationToken.None)); } catch (Exception) { }
                _result.Text = $"Saved. {_set.Rules.Count(r => r.Enabled)} rule(s) will sort new mail while Saddlebag is open.";
                return;
            }

            var r = await Task.Run(() => AppServices.Rules.DeployAsync(a, _set, false, CancellationToken.None));
            if (!r.Done && r.OtherActiveScript is { } other)
            {
                var keep = MessageBox.Show(this,
                    $"The server already has rules switched on (a script called \"{other}\"), maybe set up in webmail.\n\n" +
                    "Yes: keep them, and run them before Saddlebag's rules.\nNo: replace them with Saddlebag's rules.",
                    "Inbox rules", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (keep == MessageBoxResult.Cancel) { _result.Text = "Saved here, not sent to the server."; return; }
                if (keep == MessageBoxResult.Yes) { _set.IncludeScript = other; _set.Save(a.Id); }
                r = await Task.Run(() => AppServices.Rules.DeployAsync(a, _set, keep == MessageBoxResult.No, CancellationToken.None));
            }
            _result.Text = r.Done ? "✓ Saved. " + r.Message + "." : r.Message;
        }
        catch (Exception ex)
        {
            Log.Error("Rules", ex);
            _result.Text = "Saved here, but couldn't update the server: " + ex.Message;
        }
        finally
        {
            _save.IsEnabled = true;
        }
    }

    // ---------------------------------------------------------------- helpers

    private static FrameworkElement Row(string label, UIElement content)
    {
        var d = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var l = new TextBlock { Text = label, Width = 110, VerticalAlignment = VerticalAlignment.Center, Foreground = Dim };
        DockPanel.SetDock(l, Dock.Left);
        d.Children.Add(l);
        d.Children.Add(content);
        return d;
    }

    private static Button Btn(string text, Action click, bool stretch = false)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(stretch ? 0 : 8, 0, 0, 6) };
        if (stretch) b.HorizontalAlignment = HorizontalAlignment.Stretch;
        b.Click += (_, _) => click();
        return b;
    }

    private static Button Btn(string text, Func<Task> click)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        b.Click += async (_, _) => await click();
        return b;
    }
}

/// <summary>Edits one rule: conditions, actions, stop.</summary>
public sealed class RuleEditor : Window
{
    private static readonly (RuleField F, string L)[] Fields =
        [(RuleField.From, "From"), (RuleField.To, "To"), (RuleField.Cc, "Cc"), (RuleField.ToOrCc, "To or Cc"), (RuleField.Subject, "Subject"), (RuleField.Header, "Header…")];
    private static readonly (RuleOp O, string L)[] Ops =
        [(RuleOp.Contains, "contains"), (RuleOp.NotContains, "doesn't contain"), (RuleOp.Is, "is"), (RuleOp.StartsWith, "starts with"), (RuleOp.EndsWith, "ends with")];
    private static readonly (RuleActionKind K, string L)[] Kinds =
        [(RuleActionKind.MoveTo, "Move to folder"), (RuleActionKind.CopyTo, "Copy to folder"), (RuleActionKind.MarkRead, "Mark as read"), (RuleActionKind.Flag, "Flag"), (RuleActionKind.Trash, "Move to Trash")];

    private readonly Rule _rule;
    private readonly List<FolderInfo> _folders;
    private readonly StackPanel _conds = new();
    private readonly StackPanel _acts = new();

    public RuleEditor(Rule rule, List<FolderInfo> folders)
    {
        _rule = rule;
        _folders = folders.OrderBy(f => FolderRoles.Rank(f.Role)).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
        Title = "Rule";
        Width = 820; SizeToContent = SizeToContent.Height; MaxHeight = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var name = new TextBox { Text = rule.Name };
        name.TextChanged += (_, _) => _rule.Name = name.Text;
        var match = new ComboBox { Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
        match.Items.Add("all of these are true");
        match.Items.Add("any of these is true");
        match.SelectedIndex = rule.MatchAll ? 0 : 1;
        match.SelectionChanged += (_, _) => _rule.MatchAll = match.SelectedIndex == 0;
        var stop = new CheckBox { Content = "Don't run the rules below on a message this rule matched", IsChecked = rule.Stop, Margin = new Thickness(0, 10, 0, 0) };
        stop.Click += (_, _) => _rule.Stop = stop.IsChecked == true;

        var addCond = new Button { Content = "+ Condition", Padding = new Thickness(10, 3, 10, 3), HorizontalAlignment = HorizontalAlignment.Left };
        addCond.Click += (_, _) => { _rule.Conditions.Add(new RuleCondition()); Fill(); };
        var addAct = new Button { Content = "+ Action", Padding = new Thickness(10, 3, 10, 3), HorizontalAlignment = HorizontalAlignment.Left };
        addAct.Click += (_, _) => { _rule.Actions.Add(new RuleAction()); Fill(); };

        var ok = new Button { Content = "OK", IsDefault = true, Padding = new Thickness(22, 5, 22, 5), Margin = new Thickness(0, 0, 8, 0) };
        ok.SetResourceReference(StyleProperty, "AccentButtonStyle");
        ok.Click += (_, _) =>
        {
            var problem = Validate();
            if (problem is not null) { MessageBox.Show(this, problem, "Rule", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            DialogResult = true;
        };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(14, 5, 14, 5) };

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(Label("Name"));
        root.Children.Add(name);
        root.Children.Add(Label("When a message arrives and"));
        root.Children.Add(match);
        root.Children.Add(new Border { Height = 6 });
        root.Children.Add(_conds);
        root.Children.Add(addCond);
        root.Children.Add(Label("then"));
        root.Children.Add(_acts);
        root.Children.Add(addAct);
        root.Children.Add(stop);
        root.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0), Children = { ok, cancel } });
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Fill();
    }

    private static TextBlock Label(string t) => new()
    {
        Text = t, Margin = new Thickness(0, 12, 0, 4), FontWeight = FontWeights.SemiBold,
    };

    private string? Validate()
    {
        if (string.IsNullOrWhiteSpace(_rule.Name)) return "Give the rule a name.";
        if (_rule.Conditions.Count == 0 || _rule.Conditions.Any(c => string.IsNullOrWhiteSpace(c.Value))) return "Every condition needs some text to look for.";
        if (_rule.Conditions.Any(c => c.Field == RuleField.Header && string.IsNullOrWhiteSpace(c.HeaderName))) return "Enter the header name (e.g. List-Id).";
        if (_rule.Actions.Count == 0) return "Add at least one action.";
        if (_rule.Actions.Any(a => a.Kind is RuleActionKind.MoveTo or RuleActionKind.CopyTo && string.IsNullOrEmpty(a.Folder))) return "Pick a folder for each move or copy.";
        if (_rule.Actions.Count(a => a.Kind is RuleActionKind.MoveTo or RuleActionKind.Trash) > 1) return "A message can only be moved to one place.";
        return null;
    }

    private void Fill()
    {
        _conds.Children.Clear();
        foreach (var c in _rule.Conditions.ToList())
        {
            var field = Combo(Fields.Select(x => x.L), Array.FindIndex(Fields, x => x.F == c.Field), 130);
            var header = new TextBox { Width = 120, Text = c.HeaderName ?? "", Margin = new Thickness(6, 0, 0, 0), ToolTip = "Header name, e.g. List-Id",
                                       Visibility = c.Field == RuleField.Header ? Visibility.Visible : Visibility.Collapsed };
            var op = Combo(Ops.Select(x => x.L), Array.FindIndex(Ops, x => x.O == c.Op), 140);
            var value = new TextBox { Text = c.Value, Margin = new Thickness(6, 0, 6, 0) };
            var remove = new Button { Content = "✕", Padding = new Thickness(8, 2, 8, 2), ToolTip = "Remove" };
            field.SelectionChanged += (_, _) => { c.Field = Fields[field.SelectedIndex].F; header.Visibility = c.Field == RuleField.Header ? Visibility.Visible : Visibility.Collapsed; };
            header.TextChanged += (_, _) => c.HeaderName = header.Text.Trim();
            op.SelectionChanged += (_, _) => c.Op = Ops[op.SelectedIndex].O;
            value.TextChanged += (_, _) => c.Value = value.Text;
            remove.Click += (_, _) => { _rule.Conditions.Remove(c); Fill(); };
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            foreach (var el in new UIElement[] { field, header, op }) { DockPanel.SetDock(el, Dock.Left); row.Children.Add(el); }
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(value);
            _conds.Children.Add(row);
        }

        _acts.Children.Clear();
        foreach (var a in _rule.Actions.ToList())
        {
            var kind = Combo(Kinds.Select(x => x.L), Array.FindIndex(Kinds, x => x.K == a.Kind), 170);
            var folder = Combo(_folders.Select(FolderLabel), _folders.FindIndex(f => f.Path == a.Folder), 0);
            folder.Margin = new Thickness(6, 0, 6, 0);
            folder.Visibility = a.Kind is RuleActionKind.MoveTo or RuleActionKind.CopyTo ? Visibility.Visible : Visibility.Hidden;
            var remove = new Button { Content = "✕", Padding = new Thickness(8, 2, 8, 2), ToolTip = "Remove" };
            kind.SelectionChanged += (_, _) =>
            {
                a.Kind = Kinds[kind.SelectedIndex].K;
                folder.Visibility = a.Kind is RuleActionKind.MoveTo or RuleActionKind.CopyTo ? Visibility.Visible : Visibility.Hidden;
            };
            folder.SelectionChanged += (_, _) => a.Folder = folder.SelectedIndex >= 0 ? _folders[folder.SelectedIndex].Path : null;
            remove.Click += (_, _) => { _rule.Actions.Remove(a); Fill(); };
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(kind, Dock.Left);
            row.Children.Add(kind);
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(folder);
            _acts.Children.Add(row);
        }
    }

    private static string FolderLabel(FolderInfo f) =>
        f.Role == FolderRoles.Inbox ? "Inbox" : f.Path.StartsWith("INBOX" + f.Delimiter, StringComparison.OrdinalIgnoreCase) ? "Inbox" + f.Path[5..] : f.Path;

    private static ComboBox Combo(IEnumerable<string> items, int selected, double width)
    {
        var c = new ComboBox();
        if (width > 0) c.Width = width;
        foreach (var i in items) c.Items.Add(i);
        c.SelectedIndex = selected;
        return c;
    }
}
