using Saddlebag.Core.Storage;
using Xunit;

namespace Saddlebag.Core.Tests;

public class AddressSuggestionTests
{
    private static MailIndex NewIndex()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "saddlebag-tests")).FullName;
        var ix = new MailIndex(Path.Combine(dir, Guid.NewGuid() + ".db"));
        ix.OwnAddresses = () => ["me@example.com"];
        ix.SaveContact(new Contact { DisplayName = "Anne Brennan", Emails = ["anne@example.org"] });
        ix.AddWrittenTo(["Brian Walsh <brian@example.net>", "me@example.com"]);
        ix.CollectAddress("ben@example.ie", "Ben Kelly", 3);
        return ix;
    }

    [Fact]
    public void Nothing_typed_lists_contacts_and_people_written_to_but_never_yourself()
    {
        var all = NewIndex().SuggestAddresses("").Select(s => s.Email).ToList();
        Assert.Equal("anne@example.org", all[0]);
        Assert.Contains("brian@example.net", all);
        Assert.Contains("ben@example.ie", all);
        Assert.DoesNotContain("me@example.com", all);
    }

    [Fact]
    public void Typing_matches_the_start_of_any_word_of_the_name()
    {
        var ix = NewIndex();
        Assert.Equal("anne@example.org", Assert.Single(ix.SuggestAddresses("bren")).Email);
        Assert.Equal(["ben@example.ie"], ix.SuggestAddresses("kel").Select(s => s.Email));
        Assert.Equal(["anne@example.org", "ben@example.ie", "brian@example.net"], ix.SuggestAddresses("b").Select(s => s.Email).Order());
    }

    [Theory]
    [InlineData("no-reply@shop.com", true)]
    [InlineData("account-security-noreply@microsoft.com", true)]
    [InlineData("notifications@github.com", true)]
    [InlineData("anne@example.org", false)]
    public void Automated_senders_are_recognised(string email, bool automated) =>
        Assert.Equal(automated, MailIndex.LooksAutomated(email));
}
