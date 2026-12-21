using System.Collections.Concurrent;
using System.Net.NetworkInformation;
using MailKit;
using MailKit.Net.Imap;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Security;
using Saddlebag.Core.Storage;

namespace Saddlebag.Core.Sync;

public sealed record AccountStatus(string AccountId, string Text, bool Busy, bool Error);

/// <summary>
/// Keeps every account up to date in the background: a full sync at start and every
/// few minutes, plus IMAP IDLE on the inbox so new mail shows up within seconds.
/// Events fire on background threads.
/// </summary>
public sealed class SyncService : IDisposable
{
    private readonly AccountStore _accounts;
    private readonly CredentialStore _creds;
    private readonly BlobStore _blobs;
    private readonly MailIndex _index;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, Worker> _workers = new();

    /// <summary>Folders whose contents changed (ids). Empty array = refresh everything.</summary>
    public event Action<IReadOnlyCollection<long>>? FoldersChanged;
    public event Action<AccountStatus>? StatusChanged;
    /// <summary>New messages arrived in an inbox (location ids).</summary>
    public event Action<AccountConfig, IReadOnlyList<long>>? NewMail;
    /// <summary>An account's mailbox size, read on each full sync (only for servers that report it).</summary>
    public event Action<string, MailboxQuota>? QuotaChanged;

    private readonly ConcurrentDictionary<string, MailboxQuota> _quotas = new();
    public MailboxQuota? QuotaOf(string accountId) => _quotas.GetValueOrDefault(accountId);

    /// <summary>A dropped connection shows "Reconnecting…" this long before it counts as a problem.</summary>
    public static readonly TimeSpan ReconnectGrace = TimeSpan.FromMinutes(3);

    /// <summary>Runs inbox rules on new mail when they don't run on the server (set by the app).</summary>
    public Rules.RulesService? Rules { get; set; }

    /// <summary>Changes made while the server was away are sent through this before each sync (set by the app).</summary>
    public MailActions? Actions { get; set; }

    /// <summary>For the log: problems (each once, not on every retry), and the all-clear after a run of failures.</summary>
    public Action<string, Exception>? Error { get; set; }
    public Action<string>? Info { get; set; }

    public SyncService(AccountStore accounts, CredentialStore creds, BlobStore blobs, MailIndex index)
    {
        _accounts = accounts;
        _creds = creds;
        _blobs = blobs;
        _index = index;
        _accounts.Changed += (_, _) => Reconcile();
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailability;
    }

    /// <summary>Back online (woke from sleep, cable back in): retry now instead of waiting out the backoff.</summary>
    private void OnNetworkAvailability(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (!e.IsAvailable) return;
        _ = Task.Delay(TimeSpan.FromSeconds(3)).ContinueWith(_ =>
        {
            foreach (var w in _workers.Values) w.NetworkBack();
        });
    }

    public void Start() => Reconcile();

    /// <summary>Starts workers for new/enabled accounts and stops removed ones.</summary>
    private void Reconcile()
    {
        var wanted = _accounts.All.Where(a => a.Enabled && a.Kind == AccountKind.Imap).ToDictionary(a => a.Id);
        foreach (var (id, w) in _workers)
            if (!wanted.ContainsKey(id) && _workers.TryRemove(id, out var gone)) gone.Dispose();
        foreach (var (id, a) in wanted)
            _workers.GetOrAdd(id, _ => new Worker(this, a.Id)).Kick(null);
    }

    public void SyncNow(string? accountId = null, string? folderPath = null)
    {
        foreach (var (id, w) in _workers)
            if (accountId is null || id == accountId) w.Kick(folderPath);
    }

    public void Dispose()
    {
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailability;
        _cts.Cancel();
        foreach (var w in _workers.Values) w.Dispose();
        _workers.Clear();
    }

    private sealed class Worker : IDisposable
    {
        private readonly SyncService _svc;
        private readonly string _accountId;
        private readonly CancellationTokenSource _cts;
        private readonly SemaphoreSlim _signal = new(0);
        private readonly SemaphoreSlim _idleWake = new(0);
        private volatile bool _failing;
        private readonly ConcurrentQueue<string?> _requests = new();
        private DateTime _lastFull = DateTime.MinValue;
        private readonly HashSet<string> _logged = new();

        public Worker(SyncService svc, string accountId)
        {
            _svc = svc;
            _accountId = accountId;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(svc._cts.Token);
            _ = Task.Run(() => SyncLoop(_cts.Token));
            _ = Task.Run(() => IdleLoop(_cts.Token));
        }

        private AccountConfig? Account => _svc._accounts.Get(_accountId);

        public void Kick(string? folderPath)
        {
            _requests.Enqueue(folderPath);
            _signal.Release();
        }

        /// <summary>The network came back: a failing sync retries now, and IDLE reconnects.</summary>
        public void NetworkBack()
        {
            if (_failing) Kick(null);
            _idleWake.Release();
        }

        private void Status(string text, bool busy = false, bool error = false) =>
            _svc.StatusChanged?.Invoke(new AccountStatus(_accountId, text, busy, error));

        /// <summary>A folder or rule that fails the same way on every sync is logged once per session.</summary>
        private void LogOnce(string what, Exception ex)
        {
            if (_logged.Add(what + "|" + ex.Message)) _svc.Error?.Invoke($"{Account}: {what}", ex);
        }

        private async Task SyncLoop(CancellationToken ct)
        {
            var failures = 0;
            DateTime? failingSince = null;
            var reported = false;
            while (!ct.IsCancellationRequested)
            {
                var account = Account;
                if (account is null) return;
                var interval = TimeSpan.FromMinutes(Math.Max(1, account.CheckIntervalMinutes));
                var wait = failures > 0 ? TimeSpan.FromSeconds(Math.Min(300, 15 * Math.Pow(2, failures - 1))) : interval;
                try { await _signal.WaitAsync(wait, ct); }
                catch (OperationCanceledException) { return; }

                // Collapse queued requests: any full request wins.
                bool full = DateTime.UtcNow - _lastFull >= interval;
                var folders = new HashSet<string>();
                while (_requests.TryDequeue(out var r)) { if (r is null) full = true; else folders.Add(r); }
                while (_signal.CurrentCount > 0) _signal.Wait(0);

                account = Account;
                if (account is null) return;
                try
                {
                    if (_svc.Actions is not null) await _svc.Actions.FlushPendingAsync(account.Id, ct);
                    var syncer = new ImapSyncer(account, _svc._creds, _svc._blobs, _svc._index) { Error = LogOnce };
                    var lastRaise = DateTime.UtcNow;
                    var progress = new SyncProgressHandler(p =>
                    {
                        Status(p.Message ?? (p.Total > 0 ? $"{FolderName(p.Folder)}: {p.Done:N0} of {p.Total:N0}" : $"Checking {FolderName(p.Folder)}"), true);
                        if (DateTime.UtcNow - lastRaise > TimeSpan.FromSeconds(3))
                        {
                            lastRaise = DateTime.UtcNow;
                            _svc.FoldersChanged?.Invoke([]);
                        }
                    });

                    Status("Checking mail…", true);
                    SyncResult result;
                    if (full)
                    {
                        result = await syncer.SyncAsync(progress, ct);
                        _lastFull = DateTime.UtcNow;
                    }
                    else
                    {
                        int added = 0, removed = 0;
                        var inbox = new List<long>();
                        foreach (var f in folders)
                        {
                            var r = await syncer.SyncOneAsync(f, progress, ct);
                            added += r.NewMessages; removed += r.Removed; inbox.AddRange(r.NewInboxLocationIds);
                        }
                        result = new SyncResult(added, removed, inbox);
                    }

                    if (failures > 0) _svc.Info?.Invoke($"{account}: syncing again after {failures} failed tries");
                    failures = 0;
                    failingSince = null;
                    reported = false;
                    _failing = false;
                    if (syncer.Quota is { } quota)
                    {
                        _svc._quotas[account.Id] = quota;
                        _svc.QuotaChanged?.Invoke(account.Id, quota);
                    }
                    Status($"Up to date · {DateTime.Now:HH:mm}");
                    _svc.FoldersChanged?.Invoke([]);
                    if (result.NewInboxLocationIds.Count > 0)
                    {
                        IReadOnlyList<long> left = result.NewInboxLocationIds;
                        try { if (_svc.Rules is not null) left = await _svc.Rules.ApplyToNewMailAsync(account, left, ct); }
                        catch (Exception ex) when (ex is not OperationCanceledException) { Status("Rules: " + ex.Message, error: true); LogOnce("Rules", ex); }
                        if (left.Count > 0) _svc.NewMail?.Invoke(account, left);
                        _svc.FoldersChanged?.Invoke([]);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (MissingPasswordException ex)
                {
                    Status(ex.Message, error: true);
                    LogOnce("Sync", ex);
                    try { await _signal.WaitAsync(ct); _signal.Release(); } catch (OperationCanceledException) { return; }
                }
                catch (Exception ex)
                {
                    failures++;
                    _failing = true;
                    failingSince ??= DateTime.UtcNow;
                    var dropped = NetworkErrors.IsTransient(ex);
                    if (dropped && DateTime.UtcNow - failingSince < ReconnectGrace)
                    {
                        // A line drop or the PC waking up: usually back within seconds, so no alarm (and no stack trace) yet.
                        if (failures == 1) _svc.Info?.Invoke($"{account}: connection lost ({ex.Message}), reconnecting");
                        Status("Reconnecting…");
                    }
                    else
                    {
                        // Logged once per outage; the rest are the same outage.
                        if (!reported) { reported = true; _svc.Error?.Invoke($"{account}: Sync", ex); }
                        Status(dropped ? $"Can't reach the server since {failingSince.Value.ToLocalTime():HH:mm}" : $"Error: {ex.Message}", error: true);
                    }
                }
            }
        }

        private static string FolderName(string path) => path.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? "Inbox" : path;

        /// <summary>IMAP IDLE on the inbox; any change triggers an inbox sync.</summary>
        private async Task IdleLoop(CancellationToken ct)
        {
            var delay = TimeSpan.FromSeconds(20);
            await Task.Delay(TimeSpan.FromSeconds(5), ct).ContinueWith(_ => { });
            while (!ct.IsCancellationRequested)
            {
                var account = Account;
                if (account is null) return;
                try
                {
                    using var client = await ImapConnector.ConnectImapAsync(account, _svc._creds, ct);
                    if (!client.Capabilities.Contains(ImapCapability.Idle)) return; // periodic sync covers it
                    var inbox = client.Inbox;
                    await inbox.OpenAsync(FolderAccess.ReadOnly, ct);
                    delay = TimeSpan.FromSeconds(20);

                    while (!ct.IsCancellationRequested && client.IsConnected)
                    {
                        using var done = new CancellationTokenSource(TimeSpan.FromMinutes(9));
                        var changed = false;
                        void OnChange(object? s, EventArgs e) { changed = true; try { done.Cancel(); } catch (ObjectDisposedException) { } }
                        inbox.CountChanged += OnChange;
                        inbox.MessageFlagsChanged += OnChange;
                        inbox.MessageExpunged += OnChange;
                        try { await client.IdleAsync(done.Token, ct); }
                        finally
                        {
                            inbox.CountChanged -= OnChange;
                            inbox.MessageFlagsChanged -= OnChange;
                            inbox.MessageExpunged -= OnChange;
                        }
                        if (changed) Kick(inbox.FullName);
                        else await client.NoOpAsync(ct);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (MissingPasswordException) { delay = TimeSpan.FromMinutes(1); }
                catch (Exception) { /* network blip: retry with backoff */ }

                try { await _idleWake.WaitAsync(delay, ct); } catch (OperationCanceledException) { return; }
                while (_idleWake.CurrentCount > 0) _idleWake.Wait(0);
                delay = TimeSpan.FromSeconds(Math.Min(300, delay.TotalSeconds * 2));
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _cts.Dispose();
        }
    }

    /// <summary>IProgress that runs synchronously (Progress&lt;T&gt; posts to a sync context).</summary>
    private sealed class SyncProgressHandler(Action<SyncProgress> action) : IProgress<SyncProgress>
    {
        public void Report(SyncProgress value) => action(value);
    }
}
