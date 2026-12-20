using System.Text.Json;
using System.Text.Json.Serialization;

namespace Saddlebag.Core.Rules;

public enum RuleField { From, To, Cc, ToOrCc, Subject, Header }
public enum RuleOp { Contains, NotContains, Is, StartsWith, EndsWith }
public enum RuleActionKind { MoveTo, CopyTo, MarkRead, Flag, Trash }

/// <summary>Where an account's rules run.</summary>
public enum RulesMode
{
    /// <summary>On the server when it offers ManageSieve, otherwise in Saddlebag.</summary>
    Automatic,
    /// <summary>Always on the server (Sieve).</summary>
    Server,
    /// <summary>Always in Saddlebag, on new mail as it arrives.</summary>
    Client,
}

public sealed class RuleCondition
{
    public RuleField Field { get; set; } = RuleField.From;
    /// <summary>Header name when Field is Header.</summary>
    public string? HeaderName { get; set; }
    public RuleOp Op { get; set; } = RuleOp.Contains;
    public string Value { get; set; } = "";

    public override string ToString()
    {
        var field = Field switch { RuleField.ToOrCc => "To or Cc", RuleField.Header => HeaderName ?? "header", _ => Field.ToString() };
        var op = Op switch
        {
            RuleOp.NotContains => "doesn't contain",
            RuleOp.Is => "is",
            RuleOp.StartsWith => "starts with",
            RuleOp.EndsWith => "ends with",
            _ => "contains",
        };
        return $"{field} {op} \"{Value}\"";
    }
}

public sealed class RuleAction
{
    public RuleActionKind Kind { get; set; } = RuleActionKind.MoveTo;
    /// <summary>Folder path for MoveTo / CopyTo.</summary>
    public string? Folder { get; set; }

    public override string ToString() => Kind switch
    {
        RuleActionKind.MoveTo => $"move to {FolderLabel(Folder)}",
        RuleActionKind.CopyTo => $"copy to {FolderLabel(Folder)}",
        RuleActionKind.MarkRead => "mark read",
        RuleActionKind.Flag => "flag",
        _ => "move to Trash",
    };

    private static string FolderLabel(string? path) =>
        string.IsNullOrEmpty(path) ? "(no folder)" : path.StartsWith("INBOX/", StringComparison.OrdinalIgnoreCase) ? "Inbox/" + path[6..] : path;
}

public sealed class Rule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>All conditions must match (otherwise any one).</summary>
    public bool MatchAll { get; set; } = true;
    public List<RuleCondition> Conditions { get; set; } = new();
    public List<RuleAction> Actions { get; set; } = new();
    /// <summary>Don't run later rules on a message this rule matched.</summary>
    public bool Stop { get; set; } = true;

    public string Summary =>
        $"If {string.Join(MatchAll ? " and " : " or ", Conditions)}: {string.Join(", ", Actions)}";
}

/// <summary>An account's rules and where they run. Kept in rules\&lt;account id&gt;.json in the data folder.</summary>
public sealed class RuleSet
{
    public RulesMode Mode { get; set; } = RulesMode.Automatic;
    /// <summary>
    /// Where to reach ManageSieve, if not the IMAP server on port 4190: "host" or "host:port".
    /// Handy when the server is only reachable on the LAN (e.g. 192.168.1.10). TLS still checks the IMAP host name.
    /// </summary>
    public string? SieveAddress { get; set; }
    public List<Rule> Rules { get; set; } = new();
    /// <summary>Another active script found on the server that our script should include rather than replace.</summary>
    public string? IncludeScript { get; set; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    private static string PathFor(string accountId)
    {
        var dir = Path.Combine(AppPaths.DataRoot, "rules");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, accountId + ".json");
    }

    public static RuleSet Load(string accountId)
    {
        var path = PathFor(accountId);
        if (!File.Exists(path)) return new RuleSet();
        return JsonSerializer.Deserialize<RuleSet>(File.ReadAllText(path), Json) ?? new RuleSet();
    }

    public void Save(string accountId)
    {
        var path = PathFor(accountId);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, Json));
        File.Move(path + ".tmp", path, true);
    }
}
