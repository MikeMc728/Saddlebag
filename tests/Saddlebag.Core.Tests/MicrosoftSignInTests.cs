using Saddlebag.Core.Accounts;
using Saddlebag.Core.Import;
using Saddlebag.Core.Security;
using Saddlebag.Core.Sync;

namespace Saddlebag.Core.Tests;

public class MicrosoftSignInTests
{
    [Theory]
    [InlineData("outlook.office365.com", true)]
    [InlineData("imap-mail.outlook.com", true)]
    [InlineData("OUTLOOK.OFFICE365.COM", true)]
    [InlineData("imap.gmail.com", false)]
    [InlineData("mail.example.com", false)]
    [InlineData("outlook.com.evil.net", false)]
    public void Recognises_Microsoft_mail_servers(string host, bool expected) =>
        Assert.Equal(expected, ThunderbirdImporter.IsMicrosoftHost(host));

    [Fact]
    public async Task A_Microsoft_account_asks_for_sign_in_instead_of_a_password_and_never_touches_the_network()
    {
        var before = MicrosoftAuth.ClientId;
        MicrosoftAuth.ClientId = ""; // as in a build without a Microsoft app ID
        try
        {
            var account = new AccountConfig
            {
                Email = "me@outlook.com", Auth = AuthMethod.Microsoft,
                // An address that would hang if anything tried to connect.
                Imap = new ServerConfig { Host = "203.0.113.1", Port = 993, UserName = "me@outlook.com" },
            };
            var creds = new CredentialStore(Path.Combine(TestSetup.NewDir(), "secrets.json"));
            var ex = await Assert.ThrowsAsync<SignInRequiredException>(() => ImapConnector.ConnectImapAsync(account, creds, CancellationToken.None));
            Assert.IsAssignableFrom<MissingPasswordException>(ex); // so sync waits for the user, as for a missing password
        }
        finally { MicrosoftAuth.ClientId = before; }
    }

    [Fact]
    public async Task A_password_account_without_a_password_says_so()
    {
        var account = new AccountConfig { Email = "me@example.com", Imap = new ServerConfig { Host = "203.0.113.1", Port = 993 } };
        var creds = new CredentialStore(Path.Combine(TestSetup.NewDir(), "secrets.json"));
        var ex = await Assert.ThrowsAsync<MissingPasswordException>(() => ImapConnector.ConnectImapAsync(account, creds, CancellationToken.None));
        Assert.IsNotType<SignInRequiredException>(ex);
    }

    [Fact]
    public void Client_id_must_be_a_guid()
    {
        var before = MicrosoftAuth.ClientId;
        try
        {
            MicrosoftAuth.ClientId = "not-a-guid";
            Assert.False(MicrosoftAuth.IsConfigured);
            MicrosoftAuth.ClientId = Guid.NewGuid().ToString();
            Assert.True(MicrosoftAuth.IsConfigured);
        }
        finally { MicrosoftAuth.ClientId = before; }
    }

    [Fact]
    public void Personal_accounts_send_through_Outlook_com_and_work_accounts_through_Office_365()
    {
        Assert.Equal("smtp-mail.outlook.com", MicrosoftAuth.SmtpHostFor(personal: true));
        Assert.Equal("smtp.office365.com", MicrosoftAuth.SmtpHostFor(personal: false));
    }
}
