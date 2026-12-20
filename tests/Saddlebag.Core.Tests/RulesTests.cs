using MimeKit;
using Saddlebag.Core.Rules;
using Saddlebag.Core.Storage;

namespace Saddlebag.Core.Tests;

public class RulesTests
{
    private static readonly MessageRow Row = new()
    {
        Subject = "Your invoice for December", FromName = "Shop", FromAddress = "billing@shop.com",
        ToText = "first@example.com", CcText = "accounts@example.com",
    };

    private static Rule RuleOf(bool all, params RuleCondition[] conditions) =>
        new() { Name = "r", MatchAll = all, Conditions = conditions.ToList(), Actions = [new() { Kind = RuleActionKind.MoveTo, Folder = "INBOX/Bills" }] };

    private static bool Matches(Rule r) => RulesService.Matches(r, Row, () => new HeaderList());

    [Fact]
    public void Matches_on_sender_and_subject_ignoring_case()
    {
        Assert.True(Matches(RuleOf(true, new() { Field = RuleField.From, Value = "SHOP.COM" }, new() { Field = RuleField.Subject, Op = RuleOp.StartsWith, Value = "your invoice" })));
        Assert.False(Matches(RuleOf(true, new() { Field = RuleField.From, Value = "shop.com" }, new() { Field = RuleField.Subject, Value = "receipt" })));
    }

    [Fact]
    public void Any_of_matches_when_one_condition_does()
    {
        Assert.True(Matches(RuleOf(false, new() { Field = RuleField.Subject, Value = "receipt" }, new() { Field = RuleField.ToOrCc, Value = "accounts@" })));
    }

    [Fact]
    public void Does_not_contain_is_the_opposite_of_contains()
    {
        Assert.False(Matches(RuleOf(true, new RuleCondition { Field = RuleField.Subject, Op = RuleOp.NotContains, Value = "invoice" })));
        Assert.True(Matches(RuleOf(true, new RuleCondition { Field = RuleField.Subject, Op = RuleOp.NotContains, Value = "newsletter" })));
    }

    [Fact]
    public void Sieve_script_files_into_the_folder_and_leaves_out_disabled_rules()
    {
        var on = RuleOf(true, new RuleCondition { Field = RuleField.From, Value = "shop.com" });
        on.Name = "Bills";
        var off = RuleOf(true, new RuleCondition { Field = RuleField.From, Value = "spam.com" });
        off.Name = "Old"; off.Enabled = false;

        var script = SieveWriter.Write([on, off], "Trash");
        Assert.Contains("require", script);
        Assert.Contains("fileinto", script);
        Assert.Contains("INBOX/Bills", script);
        Assert.DoesNotContain("spam.com", script);
    }
}
