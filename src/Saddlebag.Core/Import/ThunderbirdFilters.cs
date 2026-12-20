using System.Text.RegularExpressions;
using Saddlebag.Core.Rules;

namespace Saddlebag.Core.Import;

/// <summary>Reads Thunderbird's msgFilterRules.dat into Saddlebag rules (the common conditions and actions).</summary>
public static partial class ThunderbirdFilters
{
    /// <summary>The filter file for an IMAP account in a Thunderbird profile (folder is named after the server).</summary>
    public static string FileFor(string profileDir, string imapHost) =>
        Path.Combine(profileDir, "ImapMail", imapHost, "msgFilterRules.dat");

    public static List<Rule> Load(string path)
    {
        var rules = new List<Rule>();
        if (!File.Exists(path)) return rules;

        Rule? current = null;
        string? pendingAction = null;
        foreach (var raw in File.ReadLines(path))
        {
            var m = Line().Match(raw);
            if (!m.Success) continue;
            var key = m.Groups[1].Value;
            var value = m.Groups[2].Value.Replace("\\\"", "\"").Replace("\\\\", "\\");
            switch (key)
            {
                case "name":
                    current = new Rule { Name = value, Stop = false };
                    rules.Add(current);
                    pendingAction = null;
                    break;
                case "enabled" when current is not null:
                    current.Enabled = value == "yes";
                    break;
                case "action" when current is not null:
                    pendingAction = value;
                    switch (value)
                    {
                        case "Mark read": current.Actions.Add(new RuleAction { Kind = RuleActionKind.MarkRead }); break;
                        case "Mark flagged": current.Actions.Add(new RuleAction { Kind = RuleActionKind.Flag }); break;
                        case "Delete": current.Actions.Add(new RuleAction { Kind = RuleActionKind.Trash }); break;
                        case "Stop execution": current.Stop = true; break;
                    }
                    break;
                case "actionValue" when current is not null && pendingAction is "Move to folder" or "Copy to folder":
                    current.Actions.Add(new RuleAction
                    {
                        Kind = pendingAction == "Move to folder" ? RuleActionKind.MoveTo : RuleActionKind.CopyTo,
                        Folder = FolderFromUri(value),
                    });
                    break;
                case "condition" when current is not null:
                    ParseConditions(current, value);
                    break;
            }
        }
        // Thunderbird stops after a move anyway (the message has left the inbox).
        foreach (var r in rules.Where(r => r.Actions.Any(a => a.Kind is RuleActionKind.MoveTo or RuleActionKind.Trash))) r.Stop = true;
        return rules.Where(r => r.Conditions.Count > 0 && r.Actions.Count > 0).ToList();
    }

    /// <summary>imap://user%40host@server/INBOX/Amazon → INBOX/Amazon</summary>
    private static string FolderFromUri(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u)) return uri;
        return Uri.UnescapeDataString(u.AbsolutePath.TrimStart('/'));
    }

    private static void ParseConditions(Rule rule, string text)
    {
        var any = false;
        foreach (Match m in Condition().Matches(text))
        {
            if (m.Groups["join"].Value.Equals("OR", StringComparison.OrdinalIgnoreCase)) any = true;
            var field = m.Groups["field"].Value.Trim().Trim('"');
            var op = m.Groups["op"].Value.Trim();
            var val = m.Groups["value"].Value.Trim();
            if (val.StartsWith('"') && val.EndsWith('"') && val.Length >= 2) val = val[1..^1];

            var cond = new RuleCondition { Value = val };
            switch (field.ToLowerInvariant())
            {
                case "from": cond.Field = RuleField.From; break;
                case "to": cond.Field = RuleField.To; break;
                case "cc": cond.Field = RuleField.Cc; break;
                case "to or cc": case "all addresses": cond.Field = RuleField.ToOrCc; break;
                case "subject": cond.Field = RuleField.Subject; break;
                case "body": case "date": case "age in days": case "size": case "status": case "priority": case "tag": continue; // not supported
                default: cond.Field = RuleField.Header; cond.HeaderName = field; break;
            }
            cond.Op = op switch
            {
                "doesn't contain" => RuleOp.NotContains,
                "is" => RuleOp.Is,
                "begins with" => RuleOp.StartsWith,
                "ends with" => RuleOp.EndsWith,
                _ => RuleOp.Contains,
            };
            rule.Conditions.Add(cond);
        }
        rule.MatchAll = !any;
    }

    [GeneratedRegex("^(\\w+)=\"(.*)\"\\s*$")]
    private static partial Regex Line();

    // AND (subject,contains,Amazon) OR (from,contains,"a,b")
    [GeneratedRegex("(?<join>AND|OR)\\s*\\((?<field>\"[^\"]*\"|[^,]+),(?<op>[^,]+),(?<value>\"(?:[^\"\\\\]|\\\\.)*\"|[^)]*)\\)", RegexOptions.IgnoreCase)]
    private static partial Regex Condition();
}
