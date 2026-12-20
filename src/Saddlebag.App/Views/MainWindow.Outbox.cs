using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Saddlebag.Core.Storage;
using Saddlebag.Core.Sync;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>Send later: the "2 waiting to send" button in the status bar, and the timer that sends them.</summary>
public partial class MainWindow
{
    private readonly DispatcherTimer _outboxTimer = new() { Interval = TimeSpan.FromSeconds(30) };

    private void StartOutbox()
    {
        AppServices.Outbox.Changed += () => Dispatcher.BeginInvoke(UpdateOutboxButton);
        _outboxTimer.Tick += async (_, _) => await SendOutboxAsync();
        _outboxTimer.Start();
        UpdateOutboxButton();
        _ = SendOutboxAsync(); // anything that came due while Saddlebag was closed
    }

    private void UpdateOutboxButton()
    {
        var entries = AppServices.Outbox.Entries;
        OutboxButton.Visibility = entries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var failing = entries.Count(e => e.LastError is not null);
        OutboxButton.Content = (entries.Count == 1 ? "1 waiting to send" : $"{entries.Count} waiting to send") + (failing > 0 ? " (problem)" : "");
        var next = entries.OrderBy(e => e.SendAt).FirstOrDefault();
        OutboxButton.ToolTip = next is null ? null : $"Next: \"{next.Subject}\" at {next.SendAt:ddd d MMM HH:mm}. Click to see them all.";
    }

    public async Task SendOutboxAsync(IEnumerable<string>? now = null)
    {
        if (now is null && !AppServices.Outbox.Entries.Any(e => e.SendAt <= DateTime.Now && (e.RetryAt is null || e.RetryAt <= DateTime.Now))) return;
        List<OutboxEntry> sent;
        try { sent = await Task.Run(() => AppServices.Outbox.SendDueAsync(now)); }
        catch (Exception ex) { Log.Error("Send later", ex); return; }
        if (sent.Count == 0) return;
        foreach (var account in sent.Select(e => e.AccountId).Distinct())
            AppServices.Sync.SyncNow(account, AppServices.Index.FindFolderByRole(account, FolderRoles.Sent)?.Path ?? "INBOX");
        StatusText.Text = sent.Count == 1 ? $"Sent \"{sent[0].Subject}\" (written earlier, sent later)" : $"Sent {sent.Count} messages that were waiting";
    }

    /// <summary>Called by a compose window once its message is in the outbox.</summary>
    public void ScheduledNote(OutboxEntry e)
    {
        UpdateOutboxButton();
        StatusText.Text = $"\"{e.Subject}\" will go {e.SendAt:dddd d MMM 'at' HH:mm}. Saddlebag needs to be running then (the tray is fine).";
    }

    private void OutboxButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = OutboxButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        foreach (var entry in AppServices.Outbox.Entries.OrderBy(x => x.SendAt))
        {
            var account = AppServices.Accounts.Get(entry.AccountId);
            var item = new MenuItem
            {
                Header = $"{entry.SendAt:ddd d MMM HH:mm}   {(entry.Subject.Length > 0 ? entry.Subject : "(no subject)")}   to {entry.To}",
                ToolTip = entry.LastError is null ? $"From {account}" : $"Didn't go yet: {entry.LastError}\nTrying again at {entry.RetryAt:HH:mm}.",
            };
            var captured = entry;
            void Add(string header, Action action)
            {
                var mi = new MenuItem { Header = header };
                mi.Click += (_, _) => action();
                item.Items.Add(mi);
            }
            if (entry.LastError is not null) item.Items.Add(new MenuItem { Header = "Problem: " + entry.LastError, IsEnabled = false });
            Add("Send now", () => _ = SendOutboxAsync([captured.Id]));
            Add("Change the time…", () =>
            {
                if (TimePicker.Pick(this, "Send at", "Send then", captured.SendAt) is { } when)
                {
                    AppServices.Outbox.Reschedule(captured, when);
                    StatusText.Text = $"\"{captured.Subject}\" will now go {when:dddd d MMM 'at' HH:mm}.";
                }
            });
            Add("Open it to change (takes it out of the queue)", () => EditScheduled(captured));
            Add("Don't send it…", () =>
            {
                if (MessageBox.Show(this, $"Throw away \"{captured.Subject}\" without sending it?", "Saddlebag",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                AppServices.Outbox.Remove(captured);
                StatusText.Text = $"\"{captured.Subject}\" won't be sent.";
            });
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void EditScheduled(OutboxEntry entry)
    {
        try
        {
            var message = AppServices.Outbox.LoadMessage(entry);
            var w = ComposeWindow.FromScheduled(entry, message);
            AppServices.Outbox.Remove(entry);
            w.Show();
        }
        catch (Exception ex)
        {
            Log.Error("Open scheduled message", ex);
            MessageBox.Show(this, "Couldn't open it: " + ex.Message, "Saddlebag", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
