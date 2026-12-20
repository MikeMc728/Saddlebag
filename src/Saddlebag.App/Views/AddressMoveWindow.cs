using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Security;
using Saddlebag.Core.Storage;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>
/// Moving to a new address: everyone who still writes to an old one, a company (or a person) per line,
/// with a tick for "updated" or "not needed". A ticked sender that writes to the old address again is flagged, and
/// one that already writes to the new address is suggested as done.
/// </summary>
public sealed class AddressMoveWindow : Window
{
    private static AddressMoveWindow? _open;

    private readonly MainWindow _main;
    private readonly ObservableCollection<MoveRow> _rows = [];
    private readonly ListView _list;
    private readonly ComboBox _old = new() { MinWidth = 260, Margin = new Thickness(0, 0, 16, 0) };
    private readonly ComboBox _new = new() { MinWidth = 220, Margin = new Thickness(0, 0, 16, 0) };
    private readonly ComboBox _since = new()
    {
        Width = 150, Margin = new Thickness(0, 0, 16, 0), SelectedIndex = 1,
        ItemsSource = new[] { "the last year", "the last 2 years", "the last 5 years", "any time" },
    };
    private readonly TextBox _filter = new() { Width = 200, Margin = new Thickness(0, 0, 16, 0), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly CheckBox _hideDone = new() { Content = "Hide done", IsChecked = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _summary = new() { Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _freshness = new() { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly Button _tickSuggested = new() { Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly DispatcherTimer _filterTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private List<MoveRow> _all = [];
    private int _loadVersion;

    public static void ShowFor(MainWindow owner)
    {
        if (_open is not null) { _open.Activate(); return; }
        _open = new AddressMoveWindow(owner);
        _open.Closed += (_, _) => _open = null;
        _open.Show();
    }

    private AddressMoveWindow(MainWindow main)
    {
        _main = main;
        Owner = main;
        Title = "Moving to a new address";
        Icon = main.Icon;
        Width = 1180;
        Height = 780;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _list = GridList.Create(OnButton);
        _list.ItemsSource = _rows;
        GridList.Column(_list, "Updated", 76,
            "<CheckBox Tag='updated' IsChecked='{Binding IsUpdated, Mode=OneWay}' HorizontalAlignment='Center' MinWidth='0' " +
            "ToolTip='I have given them my new address' />");
        GridList.Column(_list, "Not needed", 100,
            "<CheckBox Tag='skip' IsChecked='{Binding IsNotNeeded, Mode=OneWay}' HorizontalAlignment='Center' MinWidth='0' " +
            "ToolTip='Nothing to change: I don&apos;t need mail from them any more' />");
        GridList.Column(_list, "Who writes to it", 310, GridList.NameAndAddress);
        GridList.Column(_list, "Mails", 70, GridList.Number(nameof(MoveRow.Total)));
        GridList.Column(_list, "Last mail", 240, GridList.LastMail);
        GridList.Column(_list, "", 290,
            "<StackPanel Orientation='Horizontal'>" +
            "<TextBlock Text='{Binding Note}' Foreground='{Binding NoteBrush}' FontWeight='{Binding NoteWeight}' VerticalAlignment='Center' " +
            "TextWrapping='Wrap' Width='200' Margin='0,0,8,0' ToolTip='{Binding NoteTip}' />" +
            GridList.Button("show", "Show", tip: "Show their mail to the old address") +
            "</StackPanel>");

        var intro = new TextBlock
        {
            Text = "Everyone who writes to an old address, one line per company (or per person for Gmail, Outlook and the like). " +
                   "Tick each one when you've given them the new address, or when you don't need their mail any more. " +
                   "If someone you ticked writes to the old address again, they're flagged so you can chase it.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
        };

        var top = new WrapPanel();
        // Each label wraps together with its field.
        void Field(string label, UIElement field) =>
            top.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6), Children = { Label(label), field } });
        Field("Old address:", _old);
        Field("New address:", _new);
        Field("Written to in", _since);
        Field("Find:", _filter);
        top.Children.Add(_hideDone);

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
        header.Children.Add(_freshness);
        header.Children.Add(_tickSuggested);

        var root = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(bottom);
        _list.Margin = new Thickness(0, 8, 0, 0);
        root.Children.Add(_list);
        Content = root;

        // Your addresses: accounts' own ones first, then aliases.
        var primary = AppServices.Accounts.All.Select(a => a.Email.Trim().ToLowerInvariant()).ToHashSet();
        var addresses = AppServices.Accounts.All.SelectMany(a => a.AllAddresses)
            .Select(a => a.Trim().ToLowerInvariant()).Distinct()
            .OrderBy(a => primary.Contains(a) ? 0 : 1).ThenBy(a => a).ToList();
        _old.ItemsSource = addresses;
        _old.SelectedIndex = addresses.Count > 0 ? 0 : -1;

        // Where you're going: what you chose last time, or else an address on your own domain (not a free mail provider).
        var own = AppServices.Accounts.All.Where(a => a.Kind == AccountKind.Imap && !MailCheck.IsFreemail(MailCheck.DomainOf(a.Email)))
            .Select(a => a.Email.Trim().ToLowerInvariant()).FirstOrDefault();
        var saved = AppServices.Settings.AddressMoveTo;
        _new.ItemsSource = addresses;
        _new.SelectedItem = addresses.Contains(saved) ? saved : own;

        _filterTimer.Tick += (_, _) => { _filterTimer.Stop(); Fill(); };
        _filter.TextChanged += (_, _) => { _filterTimer.Stop(); _filterTimer.Start(); };
        _hideDone.Click += (_, _) => Fill();
        _old.SelectionChanged += async (_, _) => await LoadAsync();
        _new.SelectionChanged += async (_, _) =>
        {
            AppServices.Settings.AddressMoveTo = NewAddress ?? "";
            AppServices.Settings.Save();
            await LoadAsync();
        };
        _tickSuggested.Click += (_, _) => TickSuggested();
        _since.SelectionChanged += async (_, _) => await LoadAsync();
        Loaded += async (_, _) => await LoadAsync();
    }

    private static TextBlock Label(string text) =>
        new() { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };

    private string? OldAddress => _old.SelectedItem as string;
    private string? NewAddress => _new.SelectedItem as string;

    // For the off-screen self-test.
    internal static AddressMoveWindow? Current => _open;
    internal string SummaryText => _summary.Text;
    internal string FreshnessText => _freshness.Text;
    internal IReadOnlyList<MoveRow> Shown => _rows;
    internal void Press(string action, MoveRow row) => OnButton(action, row);
    internal void Refill() => Fill();

    private async Task LoadAsync()
    {
        if (!IsLoaded || OldAddress is not { } old) return;
        var version = ++_loadVersion;
        var since = _since.SelectedIndex switch
        {
            0 => DateTimeOffset.Now.AddYears(-1),
            1 => DateTimeOffset.Now.AddYears(-2),
            2 => DateTimeOffset.Now.AddYears(-5),
            _ => DateTimeOffset.MinValue,
        };
        _summary.Text = $"Looking for everyone who writes to {old}…";
        try
        {
            var mine = AppServices.Accounts.All.SelectMany(a => a.AllAddresses).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var to = NewAddress == old ? null : NewAddress;
            var (stats, toNew, asOf) = await Task.Run(() => (AppServices.Index.SenderStats(old),
                to is null ? [] : AppServices.Index.SenderStats(to), MailAsOf(old)));
            if (version != _loadVersion) return;
            var lastToNew = toNew.GroupBy(s => GroupOf(s.Address)).ToDictionary(g => g.Key, g => g.Max(s => s.Last));
            ShowFreshness(old, asOf);
            _all = stats
                .Where(s => !mine.Contains(s.Address) && s.Last >= since)
                .GroupBy(s => GroupOf(s.Address))
                .Select(g => new MoveRow(old, g.Key, g.ToList()) { NewAddress = to, LastToNew = lastToNew.TryGetValue(g.Key, out var l) ? l : null, AsOf = asOf })
                .ToList();
            Fill();
        }
        catch (Exception ex)
        {
            Log.Error("Address move: load", ex);
            _summary.Text = "Couldn't read the mail: " + ex.Message;
        }
    }

    /// <summary>A company per line (all its sending addresses together); a person per line on Gmail, Outlook and the like.</summary>
    private static string GroupOf(string address)
    {
        var domain = MailCheck.DomainOf(address);
        return MailCheck.IsFreemail(domain) || domain.Length == 0 ? address.ToLowerInvariant() : MailCheck.OrgOf(domain);
    }

    /// <summary>
    /// For an address whose account keeps mail on this PC only (nothing syncs into it): when its newest mail was brought in.
    /// Null when the account is synced. Past that date nobody can be seen writing to the old address.
    /// </summary>
    private static DateTime? MailAsOf(string address)
    {
        var account = AppServices.Accounts.All.FirstOrDefault(a => a.AllAddresses.Any(x => x.Trim().Equals(address, StringComparison.OrdinalIgnoreCase)));
        if (account is not { Kind: AccountKind.Local }) return null;
        return AppServices.Index.LastImport(account.Id)?.LocalDateTime ?? DateTime.MinValue;
    }

    private void ShowFreshness(string old, DateTime? asOf)
    {
        _freshness.Visibility = asOf is null ? Visibility.Collapsed : Visibility.Visible;
        if (asOf is not { } at) return;
        var days = (DateTime.Today - at.Date).Days;
        _freshness.Text = at == DateTime.MinValue
            ? $"{old} belongs to an account kept on this PC only, with no mail to go on."
            : $"{old} belongs to an account kept on this PC only: its mail stops at {at:d MMM yyyy}. Anyone who wrote there since can't be seen here.";
        _freshness.SetResourceReference(TextBlock.ForegroundProperty, days > 7 ? "CautionBrush" : "DimTextBrush");
    }

    private void TickSuggested()
    {
        var rows = _all.Where(r => r.LooksDone).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (rows.Count == 0) return;
        var names = string.Join("\n", rows.Take(30).Select(r => "    " + r.Name)) + (rows.Count > 30 ? $"\n    and {rows.Count - 30} more" : "");
        if (MessageBox.Show(this, $"Tick these {rows.Count:N0} as updated? They write to {NewAddress}, and had stopped writing to {OldAddress} a month or more before its mail was last brought in.\n\n{names}",
                "Tick the ones that look done", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        foreach (var r in rows) r.Mark(AddressMoveMark.Updated);
        AppServices.Settings.Save();
        Fill();
        _status.Text = $"Ticked {rows.Count:N0}.";
    }

    private void Fill()
    {
        var q = _filter.Text.Trim();
        IEnumerable<MoveRow> rows = _all;
        if (_hideDone.IsChecked == true) rows = rows.Where(r => !r.IsDone || r.WroteAgain);
        if (q.Length > 0) rows = rows.Where(r => r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Detail.Contains(q, StringComparison.OrdinalIgnoreCase));
        // Wrote again after you ticked them first, then the ones that look done, then still to do (most mail first), then done.
        var ordered = rows.OrderByDescending(r => r.WroteAgain).ThenByDescending(r => r.LooksDone).ThenBy(r => r.IsDone).ThenByDescending(r => r.Total).ToList();
        _rows.Clear();
        foreach (var r in ordered) _rows.Add(r);
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        var updated = _all.Count(r => r.IsUpdated);
        var notNeeded = _all.Count(r => r.IsNotNeeded);
        var again = _all.Count(r => r.WroteAgain);
        var todo = _all.Count - updated - notNeeded;
        var todoMail = _all.Where(r => !r.IsDone).Sum(r => r.Total);
        _summary.Text = _all.Count == 0
            ? $"Nobody has written to {OldAddress} in that time."
            : $"{_all.Count:N0} senders write to {OldAddress}:  {todo:N0} still to do ({todoMail:N0} mails),  {updated:N0} updated,  {notNeeded:N0} not needed" +
              (_all.Count(r => r.LooksDone) is > 0 and var look ? $".  {look:N0} of those to do look done already" : "") +
              (again > 0 ? $".  ⚠ {again:N0} wrote to the old address again after you ticked them." : ".");
        var suggested = _all.Count(r => r.LooksDone);
        _tickSuggested.Content = $"Tick the {suggested:N0} that already write to {NewAddress}…";
        _tickSuggested.Visibility = suggested > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnButton(string action, object item)
    {
        if (item is not MoveRow row) return;
        switch (action)
        {
            case "updated": row.Mark(row.IsUpdated ? null : AddressMoveMark.Updated); break;
            case "skip": row.Mark(row.IsNotNeeded ? null : AddressMoveMark.NotNeeded); break;
            case "show":
                _main.ShowSearch(row.Query);
                return;
        }
        AppServices.Settings.Save();
        UpdateSummary();
        _status.Text = row.IsDone ? $"Ticked {row.Name}." : $"{row.Name} is back on the to-do list.";
    }

    internal sealed class MoveRow : RowBase
    {
        private readonly string _key;
        private readonly List<SenderStat> _senders;

        public MoveRow(string oldAddress, string group, List<SenderStat> senders)
        {
            _key = (oldAddress + "|" + group).ToLowerInvariant();
            _senders = senders.OrderByDescending(s => s.Total).ToList();
            Group = group;
            OldAddress = oldAddress;
            var latest = senders.MaxBy(s => s.Last)!;
            Last = latest.Last;
            LastSubject = latest.LastSubject;
            Total = senders.Sum(s => s.Total);
            var person = !group.Contains('@') ? null : _senders[0];
            // A company is listed by its domain (sender names vary: "Old Photos of Cork… on Facebook"); a person by name.
            var label = _senders.Select(s => s.Name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
            var addresses = _senders.Count == 1 ? _senders[0].Address
                : $"{_senders.Count} addresses: " + string.Join(", ", _senders.Take(4).Select(s => s.Address)) + (_senders.Count > 4 ? ", …" : "");
            Name = person is not null ? (string.IsNullOrWhiteSpace(person.Name) ? person.Address : person.Name) : group;
            Detail = person is not null ? person.Address : label is null ? addresses : $"{label} · {addresses}";
        }

        public string Group { get; }
        public string OldAddress { get; }
        public string Name { get; }
        public string Detail { get; }
        public int Total { get; }
        public DateTimeOffset Last { get; }
        public string LastText => GridList.When(Last);
        public string LastSubject { get; }

        /// <summary>The address you're moving to, and when they last wrote to it (null = never).</summary>
        public string? NewAddress { get; init; }
        public DateTimeOffset? LastToNew { get; init; }
        /// <summary>Mail to the old address is only known up to here (account kept on this PC only); null = it's synced.</summary>
        public DateTime? AsOf { get; init; }

        private AddressMoveMark? MarkData => AppServices.Settings.AddressMove.TryGetValue(_key, out var m) ? m : null;
        public bool IsUpdated => MarkData?.Status == AddressMoveMark.Updated;
        public bool IsNotNeeded => MarkData?.Status == AddressMoveMark.NotNeeded;
        public bool IsDone => IsUpdated || IsNotNeeded;

        /// <summary>Mail to the old address arrived after you said you'd given them the new one.</summary>
        public bool WroteAgain => MarkData is { Status: AddressMoveMark.Updated } m && Last.LocalDateTime > m.At;

        /// <summary>
        /// Not ticked, but they write to the new address and the old one had been quiet for a month when its mail was last
        /// brought in. (Just comparing the last dates would be unfair: mail to the old address may be missing since then.)
        /// </summary>
        public bool LooksDone => !IsDone && LastToNew > Last && Last.LocalDateTime < (AsOf ?? DateTime.Now).AddDays(-QuietDays);

        /// <summary>They know the new address, but were still using the old one lately.</summary>
        private bool WritesToBoth => !IsDone && !LooksDone && LastToNew is { } l && l.LocalDateTime > DateTime.Now.AddYears(-1);

        private const int QuietDays = 30;

        /// <summary>Ticked after the newest mail we have for the old address: there's been no way to tell yet.</summary>
        private bool NotCheckedSince => IsUpdated && AsOf is { } at && at < MarkData!.At;

        public string Note => WroteAgain ? $"⚠ Wrote to the old address again ({GridList.When(Last)})"
            : IsUpdated ? $"Updated {MarkData!.At:d MMM}" + (NotCheckedSince ? " (not checked since)" : "")
            : IsNotNeeded ? "Not needed"
            : LooksDone ? $"Looks done: wrote to the new address {GridList.When(LastToNew!.Value)}"
            : WritesToBoth ? "Writes to both addresses"
            : "";

        public string NoteTip => WroteAgain
            ? $"You ticked this on {MarkData!.At:d MMM yyyy}, but mail to {OldAddress} came on {Last.LocalDateTime:d MMM yyyy}: \"{LastSubject}\". " +
              "Their records may still have the old address (some companies keep one per service)."
            : NotCheckedSince ? $"Mail to {OldAddress} on this PC stops at {AsOf:d MMM yyyy}, before you ticked this, so whether they still write there can't be seen."
            : LooksDone ? $"Their last mail to {OldAddress} was {Last.LocalDateTime:d MMM yyyy}; to {NewAddress} it was {LastToNew!.Value.LocalDateTime:d MMM yyyy}. Tick it if you've changed it (some companies have both addresses)."
            : WritesToBoth ? $"Their last mail to {OldAddress} was {Last.LocalDateTime:d MMM yyyy}; to {NewAddress} it was {LastToNew!.Value.LocalDateTime:d MMM yyyy}. You may have an account on each address, or one setting still to change."
            : "";

        public object? NoteBrush => Application.Current.TryFindResource(WroteAgain ? "FlagBrush" : LooksDone ? "GoodBrush" : "DimTextBrush");
        public FontWeight NoteWeight => WroteAgain ? FontWeights.SemiBold : FontWeights.Normal;

        /// <summary>Their mail to the old address in the main window.</summary>
        public string Query => $"from:{Group} to:{OldAddress}";

        public void Mark(string? status)
        {
            if (status is null) AppServices.Settings.AddressMove.Remove(_key);
            else AppServices.Settings.AddressMove[_key] = new AddressMoveMark { Status = status, At = DateTime.Now };
            foreach (var p in new[] { nameof(IsUpdated), nameof(IsNotNeeded), nameof(IsDone), nameof(WroteAgain), nameof(LooksDone), nameof(Note), nameof(NoteTip), nameof(NoteBrush), nameof(NoteWeight) })
                Raise(p);
        }
    }
}
