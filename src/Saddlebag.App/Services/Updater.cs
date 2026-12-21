using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using Saddlebag.Core;
using Saddlebag.Core.Security;
using Saddlebag.Core.Updates;

namespace Saddlebag.Services;

/// <summary>
/// Updates from the project's GitHub releases. A newer release = a higher version (yyyy.MM.dd.HHmm). Its installer
/// (.msi) is downloaded, checked against the release-signing key below, and run; the installer closes this copy,
/// replaces it and starts the new one. Mail, accounts and settings live elsewhere and are never touched.
/// </summary>
public static class Updater
{
    public const string Repo = "MikeMc728/Saddlebag";
    public static string ReleasesPage => $"https://github.com/{Repo}/releases";

    /// <summary>
    /// Public half of the release-signing key (ECDSA P-256). The private half stays with whoever makes releases
    /// (tools/release.ps1); a download not signed with it is never installed.
    /// </summary>
    public const string ReleaseKey =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAERncchMoo0skIUulwN6uSqpEN/jVirC0wFhV0xe6QX815nl3st8jiBevgbRhZFYAO2+ZlFJG4BeyxevK4CkV0EA==";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Saddlebag-updater");
        return c;
    }

    /// <summary>Only the installed copy updates itself (not a build run from the source folder).</summary>
    public static bool Enabled =>
        AppInfo.Version.Length > 0 &&
        string.Equals(Path.GetFullPath(Environment.ProcessPath!), Path.GetFullPath(StartupRegistration.InstalledExe), StringComparison.OrdinalIgnoreCase);

    // A newer release: its version, installer and signature downloads.

    /// <summary>The newer release, or null (none, offline, or GitHub not answering).</summary>
    public static async Task<ReleaseInfo?> CheckAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            // Testing aid: SADDLEBAG_UPDATE_FEED=<url of a release JSON> instead of GitHub (downloads are still signature-checked).
            var feed = Environment.GetEnvironmentVariable("SADDLEBAG_UPDATE_FEED") is { Length: > 0 } f ? f
                       : $"https://api.github.com/repos/{Repo}/releases/latest";
            using var req = new HttpRequestMessage(HttpMethod.Get, feed);
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await Http.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode) { Log.Info($"Update check: GitHub said {(int)resp.StatusCode}"); return null; }
            using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(cts.Token), cancellationToken: cts.Token);
            return ReleaseFeed.Parse(doc.RootElement, AppInfo.Version, ReleasesPage);
        }
        catch (Exception ex)
        {
            Log.Info($"Update check: {ex.Message}");
            return null;
        }
    }

    private static string UpdateDir => Path.Combine(AppPaths.TempDir, "update");

    /// <summary>
    /// Downloads and checks the installer, then starts it (it waits a few seconds for this copy to close).
    /// The caller exits straight after. Throws if the download fails or isn't signed with the release key.
    /// </summary>
    /// <summary>What changed after <paramref name="after"/> (up to <paramref name="upTo"/>), newest first; null if GitHub can't be reached.</summary>
    public static async Task<List<Saddlebag.Core.Updates.ReleaseNote>?> NotesBetweenAsync(string after, string? upTo = null)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases?per_page=50");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await Http.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode) { Log.Info($"Release notes: GitHub said {(int)resp.StatusCode}"); return null; }
            using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(cts.Token), cancellationToken: cts.Token);
            return ReleaseFeed.NotesBetween(doc.RootElement, after, upTo);
        }
        catch (Exception ex)
        {
            Log.Info($"Release notes: {ex.Message}");
            return null;
        }
    }

    public static async Task InstallAsync(ReleaseInfo update, bool relaunchInTray, IProgress<string>? progress = null)
    {
        if (Directory.Exists(UpdateDir)) Directory.Delete(UpdateDir, true);
        Directory.CreateDirectory(UpdateDir);
        var msi = Path.Combine(UpdateDir, $"Saddlebag-Setup-{update.Version}.msi");

        progress?.Report($"Downloading Saddlebag {update.Version}…");
        await using (var src = await Http.GetStreamAsync(update.MsiUrl))
        await using (var dst = File.Create(msi))
            await src.CopyToAsync(dst);
        var signature = await Http.GetStringAsync(update.SignatureUrl);

        progress?.Report("Checking the download…");
        bool ok;
        await using (var f = File.OpenRead(msi)) ok = ReleaseSignature.Verify(f, signature, ReleaseKey);
        if (!ok)
        {
            File.Delete(msi);
            throw new InvalidDataException("The download isn't signed with Saddlebag's release key, so it wasn't installed.");
        }

        progress?.Report("Installing…");
        Log.Info($"Installing update {update.Version}");
        // A few seconds' head start for this copy to close; then the installer swaps the files, and Saddlebag starts
        // again (the old copy, if the install was cancelled). Hidden: no console window flashes up.
        var exe = StartupRegistration.InstalledExe;
        var args = relaunchInTray ? " --tray" : "";
        var log = Path.Combine(AppPaths.LogsDir, "update-install.log");
        Process.Start(new ProcessStartInfo("cmd.exe",
            $"/d /c ping -n 4 127.0.0.1 >nul & start \"\" /wait msiexec /i \"{msi}\" /passive /norestart /l*v \"{log}\" & start \"\" \"{exe}\"{args}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        });
    }

    /// <summary>
    /// After an update: remove the downloaded installer (once it's surely finished with: 10 minutes old), and leftovers of
    /// the old file-share updater.
    /// </summary>
    public static void CleanUp()
    {
        try
        {
            if (Directory.Exists(UpdateDir) && Directory.GetFiles(UpdateDir).All(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddMinutes(-10)))
                Directory.Delete(UpdateDir, true);
            var exeDir = Path.GetDirectoryName(Environment.ProcessPath!)!;
            foreach (var f in new[] { Environment.ProcessPath + ".old", Path.Combine(exeDir, "update-source.txt") })
                if (Enabled && File.Exists(f)) File.Delete(f);
        }
        catch (Exception) { /* still locked: next start */ }
    }
}
