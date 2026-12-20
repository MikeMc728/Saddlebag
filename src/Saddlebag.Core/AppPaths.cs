namespace Saddlebag.Core;

/// <summary>
/// Where an install keeps its data. Each Windows user on each PC gets their own
/// data folder (and so their own accounts) under %LOCALAPPDATA%\Saddlebag.
/// A "portable.txt" file beside the exe switches to a Data folder next to the exe instead,
/// and SADDLEBAG_DATA overrides both (handy for testing).
/// </summary>
public static class AppPaths
{
    public static string DataRoot { get; } = Resolve();

    public static string MessagesDir => Ensure(Path.Combine(DataRoot, "messages"));
    public static string IndexDb => Path.Combine(DataRoot, "index.db");
    public static string AccountsFile => Path.Combine(DataRoot, "accounts.json");
    public static string SecretsFile => Path.Combine(DataRoot, "secrets.json");
    public static string SettingsFile => Path.Combine(DataRoot, "settings.json");
    public static string LogsDir => Ensure(Path.Combine(DataRoot, "logs"));
    public static string WebViewDir => Ensure(Path.Combine(DataRoot, "webview"));
    public static string TempDir => Ensure(Path.Combine(DataRoot, "temp"));

    public static bool IsPortable { get; private set; }

    private static string Resolve()
    {
        var env = Environment.GetEnvironmentVariable("SADDLEBAG_DATA");
        if (!string.IsNullOrWhiteSpace(env))
            return Ensure(Path.GetFullPath(env));

        var exeDir = AppContext.BaseDirectory;
        if (File.Exists(Path.Combine(exeDir, "portable.txt")))
        {
            IsPortable = true;
            return Ensure(Path.Combine(exeDir, "Data"));
        }

        return Ensure(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Saddlebag"));
    }

    private static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}
