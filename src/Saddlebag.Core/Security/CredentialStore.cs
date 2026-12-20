using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Saddlebag.Core.Security;

/// <summary>
/// Passwords, encrypted with Windows DPAPI for the current Windows user.
/// Copying secrets.json to another PC or user makes it unreadable there, on purpose:
/// each install enters its own passwords.
/// </summary>
public sealed class CredentialStore
{
    private static readonly byte[] Entropy = "Saddlebag.credentials.v1"u8.ToArray();

    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, string> _items;

    public CredentialStore(string? path = null)
    {
        _path = path ?? AppPaths.SecretsFile;
        _items = File.Exists(_path)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path)) ?? new()
            : new();
    }

    public static string ImapKey(string accountId) => $"imap:{accountId}";
    public static string SmtpKey(string accountId) => $"smtp:{accountId}";

    public string? Get(string key)
    {
        lock (_lock)
        {
            if (!_items.TryGetValue(key, out var b64)) return null;
            try
            {
                var plain = ProtectedData.Unprotect(Convert.FromBase64String(b64), Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            }
            catch (CryptographicException)
            {
                return null; // made by another Windows user or PC
            }
        }
    }

    public void Set(string key, string? value)
    {
        lock (_lock)
        {
            if (string.IsNullOrEmpty(value))
                _items.Remove(key);
            else
                _items[key] = Convert.ToBase64String(
                    ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser));

            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_items, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, _path, overwrite: true);
        }
    }

    public void RemoveAccount(string accountId)
    {
        foreach (var key in new[] { ImapKey(accountId), SmtpKey(accountId) })
            Set(key, null);
    }
}
