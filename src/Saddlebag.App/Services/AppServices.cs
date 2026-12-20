using Microsoft.Web.WebView2.Core;
using Saddlebag.Core;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Security;
using Saddlebag.Core.Storage;
using Saddlebag.Core.Sync;

namespace Saddlebag.Services;

/// <summary>The app's shared objects, created once at startup.</summary>
public static class AppServices
{
    public static AccountStore Accounts { get; private set; } = null!;
    public static CredentialStore Credentials { get; private set; } = null!;
    public static BlobStore Blobs { get; private set; } = null!;
    public static MailIndex Index { get; private set; } = null!;
    public static MailActions Actions { get; private set; } = null!;
    public static SyncService Sync { get; private set; } = null!;
    public static AppSettings Settings { get; private set; } = null!;
    public static Core.Rules.RulesService Rules { get; private set; } = null!;
    public static MailCheck MailCheck { get; private set; } = null!;
    public static SnoozeService Snooze { get; private set; } = null!;
    public static OutboxService Outbox { get; private set; } = null!;

    /// <summary>A change that couldn't reach the server yet (kept, and sent later). Fires on background threads.</summary>
    public static event Action<string>? Problem;

    private static Task<CoreWebView2Environment>? _webEnv;
    private static HashSet<string> _knownDomains = new();
    private static DateTime _knownDomainsAt = DateTime.MinValue;

    /// <summary>Sender domains you know, refreshed every 10 minutes (cheap query, but not per message).</summary>
    private static IReadOnlySet<string> KnownDomains()
    {
        if (DateTime.UtcNow - _knownDomainsAt > TimeSpan.FromMinutes(10))
        {
            try { _knownDomains = Index.KnownSenderDomains(); }
            catch (Exception ex) { Log.Error("Known sender domains", ex); }
            _knownDomainsAt = DateTime.UtcNow;
        }
        return _knownDomains;
    }

    public static void Init()
    {
        Settings = AppSettings.Load();
        Accounts = new AccountStore();
        Credentials = new CredentialStore();
        Blobs = new BlobStore();
        Index = new MailIndex { OwnAddresses = () => Accounts.All.SelectMany(a => a.AllAddresses) };
        Actions = new MailActions(Accounts, Credentials, Blobs, Index) { Problem = (what, ex) => { Log.Error(what, ex); Problem?.Invoke(what); } };
        Sync = new SyncService(Accounts, Credentials, Blobs, Index) { Actions = Actions, Error = (what, ex) => Log.Error(what, ex), Info = Log.Info };
        Rules = new Core.Rules.RulesService(Accounts, Credentials, Index, Blobs, Actions);
        Sync.Rules = Rules;
        Snooze = new SnoozeService(Index, Actions, Accounts) { Error = (what, ex) => Log.Error(what, ex) };
        if (Snooze.LoadError is { } snoozeError) Log.Error("Reading snoozes.json", snoozeError);
        Outbox = new OutboxService(Actions, Accounts, Index) { Error = (what, ex) => Log.Error(what, ex) };
        MailCheck = new MailCheck(() => Accounts.All.SelectMany(a => a.AllAddresses).ToList(), KnownDomains);
        Task.Run(CleanTemp);
    }

    /// <summary>Drag-out copies from earlier sessions, and opened attachments more than a day old.</summary>
    private static void CleanTemp()
    {
        foreach (var (sub, age) in new[] { ("drag", TimeSpan.Zero), ("open", TimeSpan.FromDays(1)) })
        {
            var dir = System.IO.Path.Combine(AppPaths.TempDir, sub);
            if (!System.IO.Directory.Exists(dir)) continue;
            foreach (var d in System.IO.Directory.GetDirectories(dir))
            {
                try { if (DateTime.Now - System.IO.Directory.GetCreationTime(d) > age) System.IO.Directory.Delete(d, true); }
                catch (Exception) { /* still open somewhere: next time */ }
            }
        }
    }

    /// <summary>One WebView2 environment (profile folder inside the data folder) for all views.</summary>
    public static Task<CoreWebView2Environment> WebEnvironment =>
        _webEnv ??= CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewDir,
            new CoreWebView2EnvironmentOptions("--disable-features=msSmartScreenProtection"));

    public static void Shutdown()
    {
        Sync?.Dispose();
        Settings?.Save();
    }
}
