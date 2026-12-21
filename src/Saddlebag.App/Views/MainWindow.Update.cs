using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Saddlebag.Core;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>"Update to …" in the status bar when GitHub has a newer release.</summary>
public partial class MainWindow
{
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(6) };
    private Saddlebag.Core.Updates.ReleaseInfo? _update;
    private string? _updateNotified;
    private DateTime _lastUpdateCheck = DateTime.MinValue;
    /// <summary>An update is downloading or installing: the corner button and Settings' one must not start a second.</summary>
    private bool _installing;

    private void StartUpdateChecks()
    {
        if (!Updater.Enabled) return;
        _updateTimer.Tick += async (_, _) => await CheckForUpdateAsync();
        _updateTimer.Start();
        // Not straight away: let the first sync have the network.
        var first = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        first.Tick += async (_, _) => { first.Stop(); await CheckForUpdateAsync(); };
        first.Start();
        // Opened from the tray hours later: look again, so the button doesn't offer a release that's since been replaced.
        Activated += async (_, _) =>
        {
            if (DateTime.UtcNow - _lastUpdateCheck > TimeSpan.FromHours(1)) await CheckForUpdateAsync();
        };
    }

    /// <summary>Also used by Settings' "Check now". Returns what it found.</summary>
    public async Task<Saddlebag.Core.Updates.ReleaseInfo?> CheckForUpdateAsync()
    {
        _lastUpdateCheck = DateTime.UtcNow;
        _update = await Updater.CheckAsync();
        if (_update is null) { UpdateButton.Visibility = Visibility.Collapsed; return null; }

        UpdateButton.Content = $"Update to {_update.Version}";
        UpdateButton.ToolTip = $"Saddlebag {_update.Version} is out (you have {AppInfo.Version}). Click to update and restart; it takes under a minute.";
        UpdateButton.Visibility = Visibility.Visible;
        if (_updateNotified != _update.Version && _tray is not null && !IsVisible)
        {
            _updateNotified = _update.Version;
            _tray.ShowBalloonTip(8000, "Saddlebag update available", $"Version {_update.Version}. Open Saddlebag and click Update in the bottom corner.",
                System.Windows.Forms.ToolTipIcon.None);
        }
        return _update;
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e) => await InstallUpdateAsync();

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
