using System.Collections.Concurrent;
using MimeKit;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Security;
using Saddlebag.Core.Storage;
using Saddlebag.Core.Sync;

namespace Saddlebag.Core.Rules;

/// <summary>
/// Decides where an account's rules run and puts them there: as a Sieve script on the server
/// when it offers ManageSieve, otherwise in Saddlebag on new mail as it arrives.
/// </summary>
public sealed class RulesService
{
    private readonly AccountStore _accounts;
    private readonly CredentialStore _creds;
    private readonly MailIndex _index;
    private readonly BlobStore _blobs;
    private readonly MailActions _actions;
    private readonly ConcurrentDictionary<string, bool> _serverAvailable = new();

    public RulesService(AccountStore accounts, CredentialStore creds, MailIndex index, BlobStore blobs, MailActions actions)
    {
        _accounts = accounts;
        _creds = creds;
        _index = index;
        _blobs = blobs;
        _actions = actions;
    }

    public static (string Host, int Port) SieveEndpoint(AccountConfig a, RuleSet set)
    {
        var addr = set.SieveAddress?.Trim();
        if (!string.IsNullOrEmpty(addr))
        {
            var colon = addr.LastIndexOf(':');
            if (colon > 0 && int.TryParse(addr[(colon + 1)..], out var p)) return (addr[..colon], p);
            return (addr, 4190);
        }
        return (a.Imap?.Host ?? "", 4190);
    }

    public Task<ManageSieve> ConnectAsync(AccountConfig a, RuleSet set, CancellationToken ct)
    {
        if (a.Kind != AccountKind.Imap || a.Imap is null) throw new ManageSieveException($"{a} has no mail server to keep rules on.");
        if (a.UsesMicrosoftSignIn) throw new ManageSieveException("Microsoft mailboxes have no Sieve rules server; rules run in Saddlebag.");
        var (host, port) = SieveEndpoint(a, set);
        var password = _creds.Get(CredentialStore.ImapKey(a.Id)) ?? throw new MissingPasswordException($"No password saved for {a}");
        var user = string.IsNullOrEmpty(a.Imap.UserName) ? a.Email : a.Imap.UserName;
        return ManageSieve.ConnectAsync(host, port, a.Imap.Host, user, password, ct);
    }

    /// <summary>Tries the rules server; returns a short description, or throws with the reason.</summary>
    public async Task<string> ProbeAsync(AccountConfig a, RuleSet set, CancellationToken ct)
    {
        await using var s = await ConnectAsync(a, set, ct);
        var scripts = await s.ListScriptsAsync(ct);
        _serverAvailable[a.Id] = true;
        var active = scripts.FirstOrDefault(x => x.Active)?.Name;
        return $"{(s.Implementation.Length > 0 ? s.Implementation : "Sieve server")} · active script: {active ?? "none"}";
    }

    /// <summary>Whether this account's rules run on the server (checks the server once for Automatic).</summary>
    public async Task<bool> RunsOnServerAsync(AccountConfig a, RuleSet set, CancellationToken ct)
    {
        if (a.Kind != AccountKind.Imap || a.UsesMicrosoftSignIn) return false;
        switch (set.Mode)
        {
            case RulesMode.Server: return true;
            case RulesMode.Client: return false;
        }
        if (_serverAvailable.TryGetValue(a.Id, out var known)) return known;
        try { await ProbeAsync(a, set, ct); return true; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _serverAvailable[a.Id] = false;
            return false;
        }
    }

    public void ForgetProbe(string accountId) => _serverAvailable.TryRemove(accountId, out _);

    public sealed record DeployResult(bool Done, string Message, string? OtherActiveScript = null);

    /// <summary>
    /// Uploads the rules as the "saddlebag" script and makes it active. If another script is
    /// active and the user hasn't decided yet, nothing changes and OtherActiveScript says which.
    /// </summary>
    public async Task<DeployResult> DeployAsync(AccountConfig a, RuleSet set, bool replaceOther, CancellationToken ct)
    {
        await using var s = await ConnectAsync(a, set, ct);
        var scripts = await s.ListScriptsAsync(ct);
        var other = scripts.FirstOrDefault(x => x.Active && x.Name != SieveWriter.ScriptName);
        if (other is not null && set.IncludeScript != other.Name && !replaceOther)
            return new DeployResult(false, "", other.Name);
        if (other is not null && !replaceOther && !s.Extensions.Contains("include"))
            return new DeployResult(false, $"The server can't combine scripts, so Saddlebag would have to replace \"{other.Name}\".", other.Name);

        var include = replaceOther ? null : set.IncludeScript;
        var trash = _index.FindFolderByRole(a.Id, FolderRoles.Trash)?.Path ?? "Trash";
        var script = SieveWriter.Write(set.Rules, trash, include);
        if (await s.CheckScriptAsync(script, ct) is { } error)
            throw new ManageSieveException("The server found a problem in the rules: " + error);
        await s.PutScriptAsync(SieveWriter.ScriptName, script, ct);
        await s.SetActiveAsync(SieveWriter.ScriptName, ct);
        _serverAvailable[a.Id] = true;
        var count = set.Rules.Count(r => r.Enabled);
        return new DeployResult(true, $"{count} rule{(count == 1 ? "" : "s")} active on the server");
    }

    /// <summary>When switching an account to "in Saddlebag", stop the server copy so mail isn't sorted twice.</summary>
    public async Task DeactivateServerAsync(AccountConfig a, RuleSet set, CancellationToken ct)
    {
        await using var s = await ConnectAsync(a, set, ct);
        var scripts = await s.ListScriptsAsync(ct);
        if (scripts.Any(x => x.Active && x.Name == SieveWriter.ScriptName))
            await s.SetActiveAsync("", ct);
    }

    // ---------------------------------------------------------- in Saddlebag

    /// <summary>
    /// Runs the account's rules on newly arrived inbox mail (only when they don't run on the server).
    /// Returns the location ids that are still in the inbox afterwards.
    /// </summary>
    public async Task<IReadOnlyList<long>> ApplyToNewMailAsync(AccountConfig a, IReadOnlyList<long> locationIds, CancellationToken ct)
    {
        var set = RuleSet.Load(a.Id);
        if (locationIds.Count == 0 || set.Rules.All(r => !r.Enabled)) return locationIds;
        if (await RunsOnServerAsync(a, set, ct)) return locationIds;

        var rows = locationIds.Select(_index.GetRowByLocation).OfType<MessageRow>().ToList();
        var remaining = new List<long>(locationIds);
        var folders = _index.GetFolders(a.Id);

        foreach (var row in rows)
        {
            HeaderList? headers = null;
            HeaderList Headers()
            {
                if (headers is not null) return headers;
                using var s = _blobs.Open(row.Blob);
                return headers = HeaderList.Load(s);
            }

            foreach (var rule in set.Rules.Where(r => r.Enabled && r.Conditions.Count > 0))
            {
                if (!Matches(rule, row, Headers)) continue;
                foreach (var act in rule.Actions.Where(x => x.Kind is RuleActionKind.MarkRead or RuleActionKind.Flag))
                    await _actions.SetFlagsAsync([row], act.Kind == RuleActionKind.MarkRead ? MailFlags.Seen : MailFlags.Flagged, true, ct);
                var move = rule.Actions.FirstOrDefault(x => x.Kind is RuleActionKind.MoveTo or RuleActionKind.Trash);
                if (move?.Kind == RuleActionKind.Trash)
                {
                    await _actions.DeleteAsync([row], ct);
                    remaining.Remove(row.LocationId);
                }
                else if (move?.Folder is { } path && folders.FirstOrDefault(f => f.Path == path) is { } dest && dest.Id != row.FolderId)
                {
                    await _actions.MoveAsync([row], dest, ct);
                    remaining.Remove(row.LocationId);
                }
                if (rule.Stop) break;
            }
        }
        return remaining;
    }

    public static bool Matches(Rule rule, MessageRow row, Func<HeaderList> headers)
    {
        bool Test(RuleCondition c)
        {
            IEnumerable<string> values = c.Field switch
            {
                RuleField.From => [$"{row.FromName} <{row.FromAddress}>"],
                RuleField.To => [row.ToText],
                RuleField.Cc => [row.CcText],
                RuleField.ToOrCc => [row.ToText, row.CcText],
                RuleField.Subject => [row.Subject],
                _ => headers().Where(h => h.Field.Equals(c.HeaderName ?? "", StringComparison.OrdinalIgnoreCase)).Select(h => h.Value),
            };
            var v = c.Value;
            bool hit = values.Any(x => c.Op switch
            {
                RuleOp.Is => x.Trim().Equals(v, StringComparison.OrdinalIgnoreCase),
                RuleOp.StartsWith => x.TrimStart().StartsWith(v, StringComparison.OrdinalIgnoreCase),
                RuleOp.EndsWith => x.TrimEnd().EndsWith(v, StringComparison.OrdinalIgnoreCase),
                _ => x.Contains(v, StringComparison.OrdinalIgnoreCase),
            });
            return c.Op == RuleOp.NotContains ? !values.Any(x => x.Contains(v, StringComparison.OrdinalIgnoreCase)) : hit;
        }
        return rule.MatchAll ? rule.Conditions.All(Test) : rule.Conditions.Any(Test);
    }
}
