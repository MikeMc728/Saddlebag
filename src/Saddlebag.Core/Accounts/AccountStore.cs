using System.Text.Json;
using System.Text.Json.Serialization;

namespace Saddlebag.Core.Accounts;

/// <summary>accounts.json in the data folder. Holds no passwords (see CredentialStore).</summary>
public sealed class AccountStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly object _lock = new();
    private List<AccountConfig> _accounts;

    public event EventHandler? Changed;

    public AccountStore(string? path = null)
    {
        _path = path ?? AppPaths.AccountsFile;
        _accounts = Load();
    }

    public IReadOnlyList<AccountConfig> All
    {
        get { lock (_lock) return _accounts.ToList(); }
    }

    public AccountConfig? Get(string id)
    {
        lock (_lock) return _accounts.FirstOrDefault(a => a.Id == id);
    }

    public void Save(AccountConfig account)
    {
        lock (_lock)
        {
            var i = _accounts.FindIndex(a => a.Id == account.Id);
            if (i >= 0) _accounts[i] = account; else _accounts.Add(account);
            Write();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Remove(string id)
    {
        lock (_lock)
        {
            _accounts.RemoveAll(a => a.Id == id);
            Write();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private List<AccountConfig> Load()
    {
        if (!File.Exists(_path)) return new();
        var text = File.ReadAllText(_path);
        return JsonSerializer.Deserialize<List<AccountConfig>>(text, Json) ?? new();
    }

    private void Write()
    {
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_accounts, Json));
        File.Move(tmp, _path, overwrite: true);
    }
}
