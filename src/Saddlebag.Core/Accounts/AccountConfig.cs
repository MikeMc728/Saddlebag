using System.Text.Json.Serialization;

namespace Saddlebag.Core.Accounts;

/// <summary>Imap = synced with a mail server. Local = mail kept on this PC only, nothing to sync (older settings files
/// may hold another value here, from a removed import feature: read as Local so that mail stays readable).</summary>
public enum AccountKind { Imap, Local }

/// <summary>How Saddlebag signs in to the account's servers.</summary>
public enum AuthMethod { Password, Microsoft }

public sealed class AccountKindConverter : JsonConverter<AccountKind>
{
    public override AccountKind Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
        reader.TokenType == System.Text.Json.JsonTokenType.Number
            ? reader.GetInt32() == 0 ? AccountKind.Imap : AccountKind.Local
            : string.Equals(reader.GetString(), "Imap", StringComparison.OrdinalIgnoreCase) ? AccountKind.Imap : AccountKind.Local;

    public override void Write(System.Text.Json.Utf8JsonWriter writer, AccountKind value, System.Text.Json.JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

public enum TransportSecurity { None, StartTls, SslOnConnect, Auto }

public sealed class ServerConfig
{
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public TransportSecurity Security { get; set; } = TransportSecurity.Auto;
    public string UserName { get; set; } = "";

    public ServerConfig Clone() => (ServerConfig)MemberwiseClone();
}

public sealed class AccountConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [JsonConverter(typeof(AccountKindConverter))] // on the property: it must win over the store's general enum converter
    public AccountKind Kind { get; set; } = AccountKind.Imap;

    /// <summary>Password (saved per server), or Microsoft sign-in (OAuth) for Outlook.com and Microsoft 365.</summary>
    public AuthMethod Auth { get; set; } = AuthMethod.Password;

    /// <summary>Name shown in the folder tree, e.g. "Gmail".</summary>
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string FullName { get; set; } = "";

    public ServerConfig? Imap { get; set; }
    public ServerConfig? Smtp { get; set; }

    /// <summary>HTML signature appended to new messages.</summary>
    public string Signature { get; set; } = "";

    /// <summary>Minutes between background checks (IDLE also pushes new INBOX mail).</summary>
    public int CheckIntervalMinutes { get; set; } = 10;

    public bool Enabled { get; set; } = true;

    /// <summary>Other addresses of yours on this account (aliases), so mail you sent from them is filed as Sent.</summary>
    public List<string> Aliases { get; set; } = new();

    /// <summary>Keep Saddlebag's contacts in step with this account's contacts server (CardDAV).</summary>
    public bool ContactsSync { get; set; }

    /// <summary>The contacts server, e.g. https://mail.example.com/SOGo/dav/ (any address on it; the books are found from there).</summary>
    public string? ContactsServer { get; set; }

    /// <summary>Connect to this address instead of what the server's name points to (the server on the local network);
    /// the certificate is still checked against the name.</summary>
    public string? ContactsConnectTo { get; set; }

    /// <summary>The address book on the server that is kept in step (found on the first sync).</summary>
    public string? ContactsBook { get; set; }

    [JsonIgnore]
    public IEnumerable<string> AllAddresses => new[] { Email }.Concat(Aliases).Where(a => !string.IsNullOrWhiteSpace(a));

    [JsonIgnore]
    public bool CanSend => Kind == AccountKind.Imap && Smtp is not null;

    [JsonIgnore]
    public bool IsGmail =>
        Imap?.Host.EndsWith("gmail.com", StringComparison.OrdinalIgnoreCase) == true ||
        Imap?.Host.EndsWith("googlemail.com", StringComparison.OrdinalIgnoreCase) == true;

    [JsonIgnore]
    public bool UsesMicrosoftSignIn => Auth == AuthMethod.Microsoft;

    [JsonIgnore]
    public string FromDisplay => string.IsNullOrWhiteSpace(FullName) ? Email : $"{FullName} <{Email}>";

    public override string ToString() => string.IsNullOrWhiteSpace(Name) ? Email : Name;
}
