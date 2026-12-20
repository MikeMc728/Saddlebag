using System.Windows.Threading;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Contacts;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>
/// Contacts kept in step with the mail server's address book (CardDAV), so the phone has the same people:
/// a couple of minutes after start, every half hour, and shortly after a contact is changed here.
/// </summary>
public partial class MainWindow
{
    private readonly DispatcherTimer _contactsTimer = new() { Interval = TimeSpan.FromMinutes(30) };
    private readonly DispatcherTimer _contactsSoon = new() { Interval = TimeSpan.FromSeconds(30) };
    private bool _contactsRunning;
    private string? _contactsLastError;

    /// <summary>The account whose server the contacts are kept in step with, if any.</summary>
    internal static AccountConfig? ContactsAccount =>
        AppServices.Accounts.All.FirstOrDefault(a => a.ContactsSync && a.Enabled && !string.IsNullOrWhiteSpace(a.ContactsServer));

    private void StartContactSync()
    {
        _contactsTimer.Tick += async (_, _) => { _contactsTimer.Interval = TimeSpan.FromMinutes(30); await SyncContactsQuietlyAsync(); };
        _contactsTimer.Interval = TimeSpan.FromMinutes(2); // not while everything is starting up
        _contactsTimer.Start();
        _contactsSoon.Tick += async (_, _) => { _contactsSoon.Stop(); await SyncContactsQuietlyAsync(); };
    }

    /// <summary>A contact was added, changed or deleted here: send it on in a little while (edits often come in a row).</summary>
    internal void ContactsEdited()
    {
        if (ContactsAccount is null) return;
        _contactsSoon.Stop();
        _contactsSoon.Start();
    }

    private async Task SyncContactsQuietlyAsync()
    {
        if (ContactsAccount is null) return;
        await RunContactSyncAsync(dryRun: false, allowManyDeletes: false);
    }

    /// <summary>Syncs (or with dryRun, only works out what a sync would do). Returns the outcome, or why it couldn't run.</summary>
    internal async Task<string> RunContactSyncAsync(bool dryRun, bool allowManyDeletes)
    {
        if (ContactsAccount is not { } a) return "Contacts sync is off.";
        if (_contactsRunning) return "A contacts sync is already running.";
        _contactsRunning = true;
        try
        {
            var sync = new ContactSync(AppServices.Accounts, AppServices.Credentials, AppServices.Index) { Log = m => Log.Info("Contacts: " + m) };
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            var result = await Task.Run(() => sync.SyncAsync(a, dryRun, cts.Token, allowManyDeletes));
            _contactsLastError = null;
            if (!dryRun && result.Changes > 0) Log.Info("Contacts synced: " + result);
            if (result.Stopped && !dryRun)
            {
                AppServices.Index.SetMeta(ContactSync.MetaKey(a.Id), DateTimeOffset.Now.ToString("O") + "|" + result);
                StatusText.Text = "Contacts sync stopped to be safe; see Settings > Contacts sync.";
            }
            if (!dryRun && (result.Downloaded + result.UpdatedHere + result.DeletedHere + result.Matched) > 0)
            {
                ContactsWindow.RefreshIfOpen();
                LoadMessages(keepSelection: true); // who counts as "people you know" may have changed
            }
            return result.ToString() + (result.Notes.Count > 0 && !result.Stopped ? "  " + string.Join(" ", result.Notes) : "");
        }
        catch (Exception ex)
        {
            var msg = ex is TaskCanceledException or OperationCanceledException ? "The contacts server didn't answer in time." : ex.Message;
            if (_contactsLastError != msg) Log.Error("Contacts sync", ex); // once, not every half hour while it's away
            _contactsLastError = msg;
            if (!dryRun) AppServices.Index.SetMeta(ContactSync.MetaKey(a.Id), DateTimeOffset.Now.ToString("O") + "|Didn't work: " + msg);
            return "Didn't work: " + msg;
        }
        finally { _contactsRunning = false; }
    }

    /// <summary>When the last sync ran and what it did, e.g. for Settings.</summary>
    internal static (DateTimeOffset At, string What)? LastContactSync(AccountConfig a)
    {
        var v = AppServices.Index.GetMeta(ContactSync.MetaKey(a.Id));
        var bar = v?.IndexOf('|') ?? -1;
        if (v is null || bar < 0) return null;
        return DateTimeOffset.TryParse(v[..bar], out var at) ? (at, v[(bar + 1)..]) : null;
    }
}
