using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Saddlebag.Core;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>"Update to …" in the status bar when GitHub has a newer release.</summary>
public partial class MainWindow
{
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(1) };
    private Saddlebag.Core.Updates.ReleaseInfo? _update;
    private string? _updateNotified;
    private DateTime _lastUpdateCheck = DateTime.MinValue;
    /// <summary>An update is downloading or installing: the corner button and Settings' one must not start a second.</summary>
    private bool _installing;
    /// <summary>What a click on the current tray notification does (null: open the mail it was about).</summary>
    private Action? _tipAction;

    /// <summary>A tray notification; <paramref name="onClick"/> runs if it's clicked.</summary>
    private void ShowTip(int ms, string title, string text, System.Windows.Forms.ToolTipIcon icon, Action? onClick = null)
    {
        if (_tray is null) return;
        _tipAction = onClick;
        _tray.ShowBalloonTip(ms, title, text, icon);
    }

    private void StartUpdateChecks()
    {
        if (!Updater.Enabled) return;
        AnnounceIfJustUpdated();
        _updateTimer.Tick += async (_, _) => await CheckForUpdateAsync();
        _updateTimer.Start();
        // Not straight away: let the first sync have the network.
        var first = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        first.Tick += async (_, _) => { first.Stop(); await CheckForUpdateAsync(); };
        first.Start();
        // Opened from the tray hours later: look again, so the button doesn't offer a release that's since been replaced.
        Activated += async (_, _) =>
        {
            if (DateTime.UtcNow - _lastUpdateCheck > TimeSpan.FromMinutes(15)) await CheckForUpdateAsync();
        };
    }

    /// <summary>Also used by Settings' "Check now". Returns what it found.</summary>
    public async Task<Saddlebag.Core.Updates.ReleaseInfo?> CheckForUpdateAsync()
    {
        _lastUpdateCheck = DateTime.UtcNow;
        _update = await Updater.CheckAsync();
        if (_update is null) { UpdateButton.Visibility = Visibility.Collapsed; return null; }

        UpdateButton.Content = $"Update to {_update.Version}";
        UpdateButton.ToolTip = $"Saddlebag {_update.Version} is out (you have {AppInfo.Version}). Click to see what's new and update.";
        UpdateButton.Visibility = Visibility.Visible;
        if (_updateNotified != _update.Version)
        {
            // Once per version (per session): a pop-up whether or not the window is open; clicking shows what changed.
            _updateNotified = _update.Version;
            ShowTip(10000, $"Saddlebag {_update.Version} is out", "Click to see what's new, then update if you like.",
                System.Windows.Forms.ToolTipIcon.Info, () => _ = ShowWhatsNewAsync());
        }
        return _update;
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e) => await ShowWhatsNewAsync();

    /// <summary>What's in the newest release (and any in between), with "Update and restart".</summary>
    internal async Task ShowWhatsNewAsync()
    {
        RestoreFromTray();
        if (await Updater.CheckAsync() is { } newest) _update = newest; // the newest, not what was found hours ago
        if (_update is null) return;
        UpdateButton.Content = $"Update to {_update.Version}";
        var notes = await Updater.NotesBetweenAsync(AppInfo.Version, _update.Version);
        var w = new WhatsNewWindow($"Saddlebag {_update.Version} is out", $"You have {AppInfo.Version}. What's changed:", notes, offerUpdate: true) { Owner = this };
        w.ShowDialog();
        if (w.UpdateChosen) await InstallUpdateAsync();
    }

    /// <summary>First start after an update: a pop-up saying so; clicking it shows what changed.</summary>
    private void AnnounceIfJustUpdated()
    {
        var s = AppServices.Settings;
        var was = s.LastRunVersion;
        var now = AppInfo.Version;
        if (was == now) return;
        s.LastRunVersion = now;
        s.Save();
        // Nothing recorded yet (first run of a version that keeps track) or a downgrade: nothing to announce.
        if (was is null || !Saddlebag.Core.Updates.ReleaseFeed.IsVersion(was) || string.CompareOrdinal(now, was) <= 0) return;

        var later = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        later.Tick += async (_, _) =>
        {
            later.Stop();
            var notes = await Updater.NotesBetweenAsync(was, now);
            var gist = notes is { Count: > 0 } ? Saddlebag.Core.Updates.ReleaseFeed.Gist(notes[0].Text) + "\n" : "";
            Log.Info($"Updated from {was} to {now}");
            StatusText.Text = $"Updated to Saddlebag {now}.";
            ShowTip(10000, $"Saddlebag updated to {now}", gist + "Click to see what changed.", System.Windows.Forms.ToolTipIcon.Info, () =>
            {
                RestoreFromTray();
                new WhatsNewWindow($"Saddlebag updated to {now}", $"What's changed since {was}:", notes, offerUpdate: false) { Owner = this }.ShowDialog();
            });
        };
        later.Start();
    }

    /// <summary>Closes and starts again (a new theme only takes hold in a fresh start).</summary>
    public void Restart()
    {
        if (Application.Current.Windows.OfType<ComposeWindow>().Any())
        {
            MessageBox.Show(this, "Send, save or close the messages you're writing first, then restart.",
                "Restart Saddlebag", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var exe = Environment.ProcessPath!;
        Process.Start(new ProcessStartInfo(exe, $"--wait-pid {Environment.ProcessId}") { UseShellExecute = false });
        ExitApp();
    }

    public async Task InstallUpdateAsync()
    {
        if (_update is null || _installing) return;
        if (Application.Current.Windows.OfType<ComposeWindow>().Any())
        {
            MessageBox.Show(this, "Saddlebag restarts to update. Send, save or close the messages you're writing first, then click Update again.",
                "Update Saddlebag", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _installing = true;
        UpdateButton.IsEnabled = false;
        try
        {
            // The button may have been found hours ago: install the newest release, not the one it first offered.
            // (Offline now: carry on with the one already found; its download is signature-checked either way.)
            StatusText.Text = "Checking for the newest version…";
            if (await Updater.CheckAsync() is { } newest && string.CompareOrdinal(newest.Version, _update.Version) > 0)
            {
                Log.Info($"Update: {newest.Version} replaces {_update.Version}, offered earlier");
                _update = newest;
                UpdateButton.Content = $"Update to {_update.Version}";
            }
            await Updater.InstallAsync(_update, relaunchInTray: !IsVisible, new Progress<string>(s => StatusText.Text = s));
            StatusText.Text = "Updating: Saddlebag closes now and starts again by itself…";
            ExitApp();
        }
        catch (Exception ex)
        {
            Log.Error("Update", ex);
            StatusText.Text = "Couldn't update: " + ex.Message;
            UpdateButton.IsEnabled = true;
            _installing = false;
        }
    }
}
