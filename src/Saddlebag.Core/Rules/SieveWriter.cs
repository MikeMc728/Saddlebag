using System.Text;

namespace Saddlebag.Core.Rules;

/// <summary>Turns Saddlebag rules into a Sieve script (RFC 5228 + fileinto, imap4flags, copy, include).</summary>
public static class SieveWriter
{
    public const string ScriptName = "saddlebag";

    public static string Write(IEnumerable<Rule> rules, string trashFolder, string? includeScript = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Managed by Saddlebag. Edit the rules in Saddlebag: changes made here are overwritten.");
        sb.AppendLine("require [\"fileinto\", \"imap4flags\", \"copy\"" + (includeScript is null ? "" : ", \"include\"") + "];");
        sb.AppendLine();
        if (includeScript is not null)
        {
            sb.AppendLine("# Your previous server rules run first.");
            sb.AppendLine($"include :personal {Quote(includeScript)};");
            sb.AppendLine();
        }

        foreach (var rule in rules.Where(r => r.Enabled && r.Conditions.Count > 0 && r.Actions.Count > 0))
        {
            sb.AppendLine($"# {rule.Name.Replace('\n', ' ').Replace('\r', ' ')}");
            var tests = rule.Conditions.Select(Test).ToList();
            var test = tests.Count == 1 ? tests[0] : (rule.MatchAll ? "allof" : "anyof") + " (" + string.Join(",\n    ", tests) + ")";
            sb.AppendLine($"if {test} {{");

            // Flags first, so they're set on the copy that gets filed.
            foreach (var a in rule.Actions.Where(a => a.Kind is RuleActionKind.MarkRead or RuleActionKind.Flag))
                sb.AppendLine($"  addflag {(a.Kind == RuleActionKind.MarkRead ? "\"\\\\Seen\"" : "\"\\\\Flagged\"")};");
            foreach (var a in rule.Actions.Where(a => a.Kind == RuleActionKind.CopyTo && !string.IsNullOrEmpty(a.Folder)))
                sb.AppendLine($"  fileinto :copy {Quote(a.Folder!)};");
            var move = rule.Actions.FirstOrDefault(a => a.Kind is RuleActionKind.MoveTo or RuleActionKind.Trash);
            if (move is not null)
                sb.AppendLine($"  fileinto {Quote(move.Kind == RuleActionKind.Trash ? trashFolder : move.Folder ?? "INBOX")};");
            if (rule.Stop) sb.AppendLine("  stop;");
            sb.AppendLine("}");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string Test(RuleCondition c)
    {
        var headers = c.Field switch
        {
            RuleField.From => "\"from\"",
            RuleField.To => "\"to\"",
            RuleField.Cc => "\"cc\"",
            RuleField.ToOrCc => "[\"to\", \"cc\"]",
            RuleField.Subject => "\"subject\"",
            _ => Quote(string.IsNullOrWhiteSpace(c.HeaderName) ? "x-unknown" : c.HeaderName.Trim()),
        };
        var (match, key) = c.Op switch
        {
            RuleOp.Is => (":is", c.Value),
            RuleOp.StartsWith => (":matches", EscapeWildcards(c.Value) + "*"),
            RuleOp.EndsWith => (":matches", "*" + EscapeWildcards(c.Value)),
            _ => (":contains", c.Value),
        };
        var test = $"header {match} {headers} {Quote(key)}";
        return c.Op == RuleOp.NotContains ? "not " + test : test;
    }

    private static string EscapeWildcards(string s) => s.Replace("\\", "\\\\").Replace("*", "\\*").Replace("?", "\\?");

    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
