using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Saddlebag.Core.Sync;
using Saddlebag.Services;
using Saddlebag.ViewModels;

namespace Saddlebag.Views;

/// <summary>Snooze: put messages away until a chosen time; they come back unread.</summary>
public partial class MainWindow
{
    private readonly DispatcherTimer _snoozeTimer = new() { Interval = TimeSpan.FromMinutes(1) };

    private void StartSnoozeTimer()
    {
        _snoozeTimer.Tick += async (_, _) => await WakeSnoozedAsync();
        _snoozeTimer.Start();
        _ = WakeSnoozedAsync(); // anything that came due while Saddlebag was closed
    }

    /// <summary>The choices, worked out from now: later today, this evening, tomorrow, the weekend, next week.</summary>
    private static List<(string Label, DateTime When)> SnoozeChoices()
    {
        var now = DateTime.Now;
        var today = now.Date;
        var list = new List<(string, DateTime)>();
        var later = now.AddHours(3);
        list.Add(($"Later today ({later:HH:mm})", new DateTime(later.Year, later.Month, later.Day, later.Hour, later.Minute, 0)));
        if (now.Hour < 17) list.Add(("This evening (18:00)", today.AddHours(18)));
        var tomorrow = today.AddDays(1).AddHours(8);
        list.Add(($"Tomorrow morning ({tomorrow:ddd} 08:00)", tomorrow));
        var sat = today.AddDays(((int)DayOfWeek.Saturday - (int)today.DayOfWeek + 7) % 7 is 0 ? 7 : ((int)DayOfWeek.Saturday - (int)today.DayOfWeek + 7) % 7).AddHours(9);
        if (now.DayOfWeek is not (DayOfWeek.Friday or DayOfWeek.Saturday)) list.Add(($"This weekend (Sat {sat:d MMM}, 09:00)", sat));
        var mon = today.AddDays(((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7 is 0 ? 7 : ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7).AddHours(8);
        list.Add(($"Next week (Mon {mon:d MMM}, 08:00)", mon));
        list.Add(($"In a month ({today.AddMonths(1):d MMM})", today.AddMonths(1).AddHours(8)));
        return list;
    }

    /// <summary>Fills the list's right-click "Snooze" menu for the selection.</summary>
    private void FillSnoozeMenu()
    {
        SnoozeMenu.Items.Clear();
        var items = Selected();
        SnoozeMenu.IsEnabled = items.Count > 0;
        if (items.Count == 0) return;

        var snoozed = items.SelectMany(i => i.Rows).Select(r => AppServices.Snooze.Find(r.Id)).OfType<SnoozeEntry>().ToList();
        if (snoozed.Count > 0)
        {
            var back = new MenuItem { Header = snoozed.Count == 1 ? $"Bring back now (was until {snoozed[0].WakeAt:ddd d MMM HH:mm})" : "Bring back now" };
            back.Click += async (_, _) => await WakeSnoozedAsync(snoozed.Select(s => s.MessageId).ToList());
            SnoozeMenu.Items.Add(back);
            SnoozeMenu.Items.Add(new Separator());
        }
        foreach (var (label, when) in SnoozeChoices())
        {
            var mi = new MenuItem { Header = label };
            mi.Click += async (_, _) => await SnoozeItemsAsync(Selected(), when);
            SnoozeMenu.Items.Add(mi);
        }
        var pick = new MenuItem { Header = "Pick a date and time…" };
        pick.Click += async (_, _) =>
        {
            if (PickSnoozeTime() is { } when) await SnoozeItemsAsync(Selected(), when);
        };
        SnoozeMenu.Items.Add(pick);
    }

    private async Task SnoozeItemsAsync(List<MessageItem> items, DateTime until)
    {
        if (items.Count == 0) return;
        foreach (var i in items) _messages.Remove(i);
        if (_shown is not null && items.Any(i => i.Rows.Any(r => r.LocationId == _shown.LocationId))) ClearReader();
        var rows = items.SelectMany(i => i.Rows).ToList();
        var hadFolder = rows.Select(r => r.AccountId).Distinct().All(a => AppServices.Snooze.SnoozedFolder(a) is not null);
        await RunAsync($"Snoozing until {until:ddd d MMM HH:mm}", () => AppServices.Snooze.SnoozeAsync(rows, until));
        if (!hadFolder) BuildTree();
        RefreshAll();
        StatusText.Text = $"Snoozed {(rows.Count == 1 ? "1 message" : $"{rows.Count} messages")} until {until:dddd d MMM, HH:mm}. It'll come back unread.";
    }

    private async Task WakeSnoozedAsync(List<long>? now = null)
    {
        if (now is null && !AppServices.Snooze.Entries.Any(e => e.WakeAt <= DateTime.Now)) return;
        List<SnoozeEntry> woken;
        try { woken = await Task.Run(() => AppServices.Snooze.WakeAsync(now)); }
        catch (Exception ex) { Log.Error("Snooze wake", ex); return; }
        if (woken.Count == 0) return;
        RefreshAll();
        StatusText.Text = woken.Count == 1 ? $"Back from snooze: {woken[0].Subject}" : $"{woken.Count} snoozed messages are back";
        if (now is null && _tray is not null && AppServices.Settings.NotifyNewMail)
            _tray.ShowBalloonTip(6000, "Back from snooze", woken.Count == 1 ? woken[0].Subject : $"{woken.Count} messages", System.Windows.Forms.ToolTipIcon.None);
    }

    private DateTime? PickSnoozeTime() => TimePicker.Pick(this, "Snooze until", "Snooze");
}
