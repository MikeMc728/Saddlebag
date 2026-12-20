using Saddlebag.Core.Accounts;
using Saddlebag.Core.Security;

namespace Saddlebag.Core.Tests;

public class AccountTests
{
    [Fact]
    public void Accounts_from_the_removed_Tuta_importer_load_as_local_accounts()
    {
        var file = Path.Combine(TestSetup.NewDir(), "accounts.json");
        File.WriteAllText(file, """
            [ { "Id": "a1", "Kind": "Tuta", "Name": "Old", "Email": "me@tuta.io", "ImportFolder": "C:\\exports", "Aliases": ["x@tuta.io"] },
              { "Id": "a2", "Kind": "Imap", "Name": "Work", "Email": "me@work.com" } ]
            """);
        var store = new AccountStore(file);
        Assert.Equal(AccountKind.Local, store.Get("a1")!.Kind);
        Assert.Equal(["x@tuta.io"], store.Get("a1")!.Aliases);
        Assert.Equal(AccountKind.Imap, store.Get("a2")!.Kind);
        Assert.Equal(AuthMethod.Password, store.Get("a2")!.Auth);
    }

    [Fact]
    public void Kind_and_sign_in_method_survive_a_save()
    {
        var file = Path.Combine(TestSetup.NewDir(), "accounts.json");
        var store = new AccountStore(file);
        store.Save(new AccountConfig { Id = "m1", Email = "me@outlook.com", Auth = AuthMethod.Microsoft });
        store.Save(new AccountConfig { Id = "l1", Email = "old@example.com", Kind = AccountKind.Local });

        var again = new AccountStore(file);
        Assert.True(again.Get("m1")!.UsesMicrosoftSignIn);
        Assert.Equal(AccountKind.Local, again.Get("l1")!.Kind);
        Assert.Contains("\"Kind\": \"Local\"", File.ReadAllText(file));
    }

    [Fact]
    public void Only_imap_accounts_with_smtp_can_send()
    {
        Assert.False(new AccountConfig { Kind = AccountKind.Local, Smtp = new ServerConfig() }.CanSend);
        Assert.True(new AccountConfig { Smtp = new ServerConfig() }.CanSend);
    }

    [Fact]
    public void Passwords_are_encrypted_on_disk_and_read_back()
    {
        var file = Path.Combine(TestSetup.NewDir(), "secrets.json");
        var creds = new CredentialStore(file);
        creds.Set(CredentialStore.ImapKey("a1"), "s3cret-Passw0rd");
        creds.Set(CredentialStore.SmtpKey("a1"), "other");

        Assert.DoesNotContain("s3cret-Passw0rd", File.ReadAllText(file));
        var again = new CredentialStore(file);
        Assert.Equal("s3cret-Passw0rd", again.Get(CredentialStore.ImapKey("a1")));

        again.RemoveAccount("a1");
        Assert.Null(new CredentialStore(file).Get(CredentialStore.ImapKey("a1")));
        Assert.Null(new CredentialStore(file).Get(CredentialStore.SmtpKey("a1")));
    }

    [Fact]
    public void Unreadable_password_entry_is_treated_as_missing()
    {
        var file = Path.Combine(TestSetup.NewDir(), "secrets.json");
        File.WriteAllText(file, """{ "imap:a1": "bm90IGVuY3J5cHRlZA==" }""");
        Assert.Null(new CredentialStore(file).Get(CredentialStore.ImapKey("a1")));
    }
}
