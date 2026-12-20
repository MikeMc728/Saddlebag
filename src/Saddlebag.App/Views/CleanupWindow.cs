using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Saddlebag.Core.Security;
using Saddlebag.Core.Storage;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>
/// Clean up: who fills your mailbox, most unread first, with unsubscribe, mark read, delete all and show per sender.
/// Junk, Trash, Sent and Drafts aren't counted.
/// </summary>
public sealed class CleanupWindow : Window
{
    private const int MaxShown = 500;
    private static CleanupWindow? _open;

    private readonly MainWindow _main;
    private readonly ObservableCollection<SenderRow> _rows = [];
    private readonly ListView _list;
    private readonly TextBox _filter = new() { Width = 260, Margin = new Thickness(0, 0, 12, 0), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly CheckBox _unreadOnly = new() { Content = "Only senders with unread mail", IsChecked = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    private readonly ComboBox _sort = new() { Width = 170, ItemsSource = new[] { "Most unread first", "Most mail first", "Latest first" }, SelectedIndex = 0 };
    private readonly TextBlock _summary = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly DispatcherTimer _filterTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private List<SenderRow> _all = [];
    private int _probeVersion;

    public static void ShowFor(MainWindow owner)
    {
        if (_open is not null) { _open.Activate(); return; }
        _open = new CleanupWindow(owner);
        _open.Closed += (_, _) => _open = null;
        _open.Show();
    }

    private CleanupWindow(MainWindow main)
    {
        _main = main;
        Owner = main;
        Title = "Clean up senders";
        Icon = main.Icon;
        Width = 1180;
        Height = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _list = GridList.Create(OnButton);
        _list.ItemsSource = _rows;
        GridList.Column(_list, "Sender", 300, GridList.NameAndAddress);
        GridList.Column(_list, "Unread", 80, GridList.Number(nameof(SenderRow.Unread), bold: true));
        GridList.Column(_list, "All mail", 80, GridList.Number(nameof(SenderRow.Total)));
        GridList.Column(_list, "Last mail", 270, GridList.LastMail);
        GridList.Column(_list, "", 410,
            "<StackPanel Orientation='Horizontal'>" +
            GridList.Button("unsub", "{Binding UnsubText}", nameof(SenderRow.CanUnsub), "{Binding UnsubTip}", nameof(SenderRow.UnsubVisibility)) +
            GridList.Button("read", "Mark read", nameof(SenderRow.HasUnread), "Mark everything from this sender as read") +
            GridList.Button("delete", "Delete all…", tip: "Move everything from this sender to the Trash") +
            GridList.Button("show", "Show", tip: "Show their mail in the main window") +
            "</StackPanel>");

        var intro = new TextBlock
        {
            Text = "Who fills your mailbox. Unsubscribe uses the list's own unsubscribe header (never a link in the mail), " +
                   "and is only offered where the sender provides one. Junk and Trash aren't counted.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
        };
        var filterLabel = new TextBlock { Text = "Find:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        top.Children.Add(filterLabel);
        top.Children.Add(_filter);
        top.Children.Add(_unreadOnly);
        top.Children.Add(_sort);

        var close = new Button { Content = "Close", Padding = new Thickness(16, 4, 16, 4), IsCancel = true };
        close.Click += (_, _) => Close();
        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(close, Dock.Right);
        bottom.Children.Add(close);
        bottom.Children.Add(_status);

        var header = new StackPanel();
        header.Children.Add(intro);
        header.Children.Add(top);
        header.Children.Add(_summary);

        var root = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(bottom);
        _list.Margin = new Thickness(0, 8, 0, 0);
        root.Children.Add(_list);
        Content = root;

        _filterTimer.Tick += (_, _) => { _filterTimer.Stop(); Fill(); };
        _filter.TextChanged += (_, _) => { _filterTimer.Stop(); _filterTimer.Start(); };
        _unreadOnly.Click += (_, _) => Fill();
        _sort.SelectionChanged += (_, _) => Fill();
        Loaded += async (_, _) => await LoadAsync();
        Closed += (_, _) => _probeVersion++;
    }

    // For the off-screen self-test.
    internal static CleanupWindow? Current => _open;
    internal string SummaryText => _summary.Text;
    internal IReadOnlyList<SenderRow> Shown => _rows;

    private async Task LoadAsync()
    {
        _summary.Text = "Counting…";
        try
        {
            var mine = AppServices.Accounts.All.SelectMany(a => a.AllAddresses).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var stats = await Task.Run(() => AppServices.Index.SenderStats());
            _all = stats.Where(s => !mine.Contains(s.Address)).Select(s => new SenderRow(s)).ToList();
            Fill();
        }
        catch (Exception ex)
        {
            Log.Error("Clean up: load", ex);
            _summary.Text = "Couldn't count: " + ex.Message;
        }
    }

    private void Fill()
    {
        var q = _filter.Text.Trim();
        IEnumerable<SenderRow> rows = _all;
        if (_unreadOnly.IsChecked == true) rows = rows.Where(r => r.Unread > 0);
        if (q.Length > 0) rows = rows.Where(r => r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Address.Contains(q, StringComparison.OrdinalIgnoreCase));
        rows = _sort.SelectedIndex switch
        {
            1 => rows.OrderByDescending(r => r.Total).ThenByDescending(r => r.Unread),
            2 => rows.OrderByDescending(r => r.Stat.Last),
            _ => rows.OrderByDescending(r => r.Unread).ThenByDescending(r => r.Total),
        };
        var matching = rows.ToList();
        _rows.Clear();
        foreach (var r in matching.Take(MaxShown)) _rows.Add(r);

        var unread = _all.Sum(r => r.Unread);
        _summary.Text = $"{_all.Count:N0} senders, {unread:N0} unread messages" +
                        (matching.Count > MaxShown ? $" · showing the first {MaxShown} of {matching.Count:N0}" : matching.Count != _all.Count ? $" · {matching.Count:N0} shown" : "");
        _ = ProbeUnsubscribeAsync(_rows.Where(r => !r.Probed).ToList());
    }

    /// <summary>Reads the headers of each sender's latest mail (in the background) to see whether it offers an unsubscribe.</summary>
    private async Task ProbeUnsubscribeAsync(List<SenderRow> rows)
    {
        var version = ++_probeVersion;
        foreach (var chunk in rows.Chunk(25))
        {
            var found = await Task.Run(() => chunk.Select(r =>
            {
                try { return (Row: r, Info: Unsubscribe.Parse(Unsubscribe.LoadHeaders(AppServices.Blobs.PathFor(r.Stat.LastBlob)))); }
                catch (Exception) { return (Row: r, Info: (UnsubscribeInfo?)null); } // file not downloaded yet, or unreadable
            }).ToList());
            if (version != _probeVersion) return;
            foreach (var (row, info) in found) row.SetUnsubscribe(info);
        }
    }

    private async void OnButton(string action, object item)
    {
        if (item is not SenderRow row || row.Busy) return;
        row.Busy = true;
        try
        {
            switch (action)
            {
                case "unsub": await UnsubscribeAsync(row); break;
                case "read": await MarkReadAsync(row); break;
                case "delete": await DeleteAllAsync(row); break;
                case "show": _main.ShowSearch("from:" + row.Address); break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Clean up: {action} {row.Address}", ex);
            _status.Text = $"Couldn't do that for {row.Address}: {ex.Message}";
        }
        finally { row.Busy = false; }
    }

    private async Task UnsubscribeAsync(SenderRow row)
    {
        if (row.Info is not { } info) return;
        var mime = await Task.Run(() => Unsubscribe.LoadHeaders(AppServices.Blobs.PathFor(row.Stat.LastBlob)));
        var mail = await Task.Run(() => AppServices.Index.ListFromSender(row.Address));
        var accountId = mail.FirstOrDefault()?.AccountId ?? AppServices.Accounts.All.FirstOrDefault()?.Id ?? "";
        var done = await _main.UnsubscribeAsync(this, info, row.Address, accountId, mime);
        if (done is null) return;
        _status.Text = done;
        row.SetUnsubscribe(info);
        if (row.Unread > 0 && MessageBox.Show(this, $"{done}\n\nMark their {row.Unread:N0} unread message(s) as read too?", "Unsubscribed",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            await MarkReadAsync(row);
    }

    private async Task MarkReadAsync(SenderRow row)
    {
        var unread = (await Task.Run(() => AppServices.Index.ListFromSender(row.Address))).Where(r => !r.Flags.HasFlag(MailFlags.Seen)).ToList();
        if (unread.Count > 0)
        {
            _status.Text = $"Marking {unread.Count:N0} message(s) from {row.Address} as read…";
            await Task.Run(() => AppServices.Actions.SetFlagsAsync(unread, MailFlags.Seen, true));
        }
        row.Unread = 0;
        _status.Text = $"Marked {unread.Count:N0} message(s) from {row.Address} as read.";
        _main.RefreshMail();
    }

    private async Task DeleteAllAsync(SenderRow row)
    {
        var mail = await Task.Run(() => AppServices.Index.ListFromSender(row.Address));
        if (mail.Count == 0) { _status.Text = $"Nothing left from {row.Address}."; return; }
        var messages = mail.Select(m => m.Id).Distinct().Count();
        if (MessageBox.Show(this,
                $"Delete all {messages:N0} message(s) from {row.Name} <{row.Address}>?\n\nThey go to each account's Trash, so you can still get them back from there for a while.",
                "Delete everything from this sender", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        _status.Text = $"Deleting {messages:N0} message(s) from {row.Address}…";
        if (!await _main.RunUndoableAsync($"Deleting {messages:N0} message(s) from {row.Address}", $"Deleted {messages:N0} from {row.Address}", () => AppServices.Actions.DeleteAsync(mail)))
        {
            _status.Text = $"Couldn't delete the mail from {row.Address}; the main window says why.";
            return;
        }
        _all.Remove(row);
        _rows.Remove(row);
        _status.Text = $"Deleted {messages:N0} message(s) from {row.Address}. Undo is in the main window's status bar.";
        _main.RefreshMail();
    }

    internal sealed class SenderRow(SenderStat stat) : RowBase
    {
        private int _unread = stat.Unread;
        private UnsubscribeInfo? _info;
        private bool _busy;

        public SenderStat Stat { get; } = stat;
        public string Address => Stat.Address;
        public string Name => string.IsNullOrWhiteSpace(Stat.Name) ? Stat.Address : Stat.Name;
        public string Detail => Stat.Address;
        public int Total => Stat.Total;
        public int Unread { get => _unread; set { Set(ref _unread, value); Raise(nameof(HasUnread)); } }
        public bool HasUnread => _unread > 0 && !_busy;
        public string LastText => GridList.When(Stat.Last);
        public string LastSubject => Stat.LastSubject;
        public bool Probed { get; private set; }
        public UnsubscribeInfo? Info => _info;
        public bool Busy { get => _busy; set { Set(ref _busy, value); Raise(nameof(HasUnread)); Raise(nameof(CanUnsub)); } }

        public bool CanUnsub => _info is not null && !_busy;
        public Visibility UnsubVisibility => _info is null ? Visibility.Hidden : Visibility.Visible;

        public string UnsubText => Unsubscribed is { } when
            ? (StillSending ? "Still sending! Again" : $"Unsubscribed {when:d MMM}")
            : "Unsubscribe";

        public string UnsubTip => Unsubscribed is { } when
            ? $"You unsubscribed on {when:d MMM yyyy}." + (StillSending ? $" They've written since ({Stat.Last.LocalDateTime:d MMM}); click to try again." : " Click to try again.")
            : _info?.Automatic == true ? "Asks the list to remove you; nothing opens." : "Opens the list's unsubscribe page in your browser.";

        private DateTime? Unsubscribed => AppServices.Settings.Unsubscribed.TryGetValue(Address.ToLowerInvariant(), out var w) ? w : null;

        // Lists may take a couple of days to stop.
        private bool StillSending => Unsubscribed is { } w && Stat.Last.LocalDateTime > w.AddDays(3);

        public void SetUnsubscribe(UnsubscribeInfo? info)
        {
            _info = info;
            Probed = true;
            Raise(nameof(CanUnsub));
            Raise(nameof(UnsubVisibility));
            Raise(nameof(UnsubText));
            Raise(nameof(UnsubTip));
        }
    }
}
