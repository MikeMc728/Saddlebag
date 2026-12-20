using System.Windows.Threading;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>The daily backup: a few minutes after start, then whenever the last one is a day old.</summary>
public partial class MainWindow
{
    private readonly DispatcherTimer _backupTimer = new() { Interval = TimeSpan.FromHours(1) };
    private bool _backupRunning;

    private void StartBackups()
    {
        _backupTimer.Tick += async (_, _) => { _backupTimer.Interval = TimeSpan.FromHours(1); await BackupIfDueAsync(); };
        _backupTimer.Interval = TimeSpan.FromMinutes(3); // not while everything is starting up
        _backupTimer.Start();
    }

    private async Task BackupIfDueAsync()
    {
        var s = AppServices.Settings;
        if (!s.BackupEnabled || s.LastBackup > DateTime.Now.AddHours(-23)) return;
        await RunBackupAsync();
    }

    /// <summary>Backs up now. Returns null when it worked, else why not.</summary>
    internal async Task<string?> RunBackupAsync()
    {
        if (_backupRunning) return "A backup is already running.";
        _backupRunning = true;
        var s = AppServices.Settings;
        try
        {
            var folder = s.BackupFolder;
            var file = await Task.Run(() => Backup.Run(folder));
            s.LastBackup = DateTime.Now;
            s.LastBackupError = null;
            s.Save();
            Log.Info("Backed up to " + file);
            return null;
        }
        catch (Exception ex)
        {
            var first = s.LastBackupError is null;
            s.LastBackupError = ex.Message;
            s.Save();
            if (first) Log.Error("Backup", ex); // once, not every hour while the share is away
            // A day or two away (a laptop off the network) is normal; after that, say so.
            if (s.LastBackup is not { } last || last < DateTime.Now.AddDays(-3))
                StatusText.Text = $"Backup hasn't worked since {(s.LastBackup is { } l ? l.ToString("d MMM") : "it was turned on")}: {ex.Message} (Settings > Backup)";
            return ex.Message;
        }
        finally { _backupRunning = false; }
    }
}
