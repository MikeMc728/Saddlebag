using System.IO;
using Microsoft.Win32;

namespace Saddlebag.Services;

/// <summary>"Start with Windows": a per-user Run entry (no admin needed) that opens Saddlebag in the tray.</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Saddlebag";

    /// <summary>Where tools/install.ps1 puts Saddlebag.</summary>
    public static string InstalledExe =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Saddlebag", "Saddlebag.exe");

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            // Prefer the installed copy, so a test build never becomes the one that starts with Windows.
            var exe = File.Exists(InstalledExe) ? InstalledExe : Environment.ProcessPath!;
            key.SetValue(ValueName, $"\"{exe}\" --tray");
        }
        else
            key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
