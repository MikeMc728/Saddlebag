using System.Diagnostics;
using Microsoft.Win32;

namespace Saddlebag.Services;

/// <summary>
/// Whether Windows opens email links and saved emails with Saddlebag. The installer offers Saddlebag to Windows
/// (Clients\Mail, RegisteredApplications); only you can make it the default, in Windows' Settings.
/// </summary>
public static class DefaultMailApp
{
    public const string LinkProgId = "Saddlebag.mailto";
    public const string FileProgId = "Saddlebag.eml";

    /// <summary>The installer has told Windows about Saddlebag (so it can be picked in Default apps).</summary>
    public static bool Registered
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications");
            return k?.GetValue("Saddlebag") is string;
        }
    }

    /// <summary>Does Saddlebag open email links, and saved emails, now?</summary>
    public static (bool Links, bool Files) State() =>
        (Choice(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\mailto\UserChoice") == LinkProgId,
         Choice(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.eml\UserChoice") == FileProgId);

    private static string? Choice(string key)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(key);
            return k?.GetValue("ProgId") as string;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Windows' Default apps, opened at Saddlebag's own page where it can (Windows 11), else the list.</summary>
    public static void OpenWindowsSettings()
    {
        foreach (var uri in new[] { "ms-settings:defaultapps?registeredAppUser=Saddlebag", "ms-settings:defaultapps" })
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); return; }
            catch (Exception ex) { Log.Info("Default apps: " + ex.Message); }
        }
    }
}
