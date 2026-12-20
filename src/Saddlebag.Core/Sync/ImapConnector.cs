using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Security;

namespace Saddlebag.Core.Sync;

/// <summary>No password saved (or, as SignInRequiredException, the Microsoft sign-in needs doing again): waits for the user.</summary>
public class MissingPasswordException(string message) : Exception(message);

public static class ImapConnector
{
    public static SecureSocketOptions ToSocketOptions(TransportSecurity s) => s switch
    {
        TransportSecurity.None => SecureSocketOptions.None,
        TransportSecurity.StartTls => SecureSocketOptions.StartTls,
        TransportSecurity.SslOnConnect => SecureSocketOptions.SslOnConnect,
        _ => SecureSocketOptions.Auto,
    };

    private static string UserOf(AccountConfig account, ServerConfig cfg) => string.IsNullOrEmpty(cfg.UserName) ? account.Email : cfg.UserName;

    /// <summary>A Microsoft sign-in token for Microsoft accounts, else null (sign in with the saved password).</summary>
    private static async Task<string?> TokenForAsync(AccountConfig account, ServerConfig cfg, CancellationToken ct) =>
        account.UsesMicrosoftSignIn ? await MicrosoftAuth.GetAccessTokenAsync(UserOf(account, cfg), ct) : null;

    public static async Task<ImapClient> ConnectImapAsync(AccountConfig account, CredentialStore creds, CancellationToken ct)
    {
        var cfg = account.Imap ?? throw new InvalidOperationException($"{account} has no IMAP server set");
        var token = await TokenForAsync(account, cfg, ct);
        var password = token is not null ? null
                       : creds.Get(CredentialStore.ImapKey(account.Id))
                         ?? throw new MissingPasswordException($"No password saved for {account} (IMAP)");

        var client = new ImapClient { Timeout = 60_000 };
        try
        {
            await client.ConnectAsync(cfg.Host, cfg.Port, ToSocketOptions(cfg.Security), ct);
            if (token is not null)
                await client.AuthenticateAsync(new SaslMechanismOAuth2(UserOf(account, cfg), token), ct);
            else
            {
                // Password accounts: never let MailKit pick an OAuth mechanism it has no token for.
                client.AuthenticationMechanisms.Remove("XOAUTH2");
                client.AuthenticationMechanisms.Remove("OAUTHBEARER");
                await client.AuthenticateAsync(UserOf(account, cfg), password!, ct);
            }
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public static async Task<SmtpClient> ConnectSmtpAsync(AccountConfig account, CredentialStore creds, CancellationToken ct)
    {
        var cfg = account.Smtp ?? throw new InvalidOperationException($"{account} has no SMTP server set");
        var token = await TokenForAsync(account, cfg, ct);
        var password = token is not null ? null
                       : creds.Get(CredentialStore.SmtpKey(account.Id))
                         ?? creds.Get(CredentialStore.ImapKey(account.Id))
                         ?? throw new MissingPasswordException($"No password saved for {account} (SMTP)");

        var client = new SmtpClient { Timeout = 120_000 };
        try
        {
            await client.ConnectAsync(cfg.Host, cfg.Port, ToSocketOptions(cfg.Security), ct);
            if (token is not null)
                await client.AuthenticateAsync(new SaslMechanismOAuth2(UserOf(account, cfg), token), ct);
            else
            {
                client.AuthenticationMechanisms.Remove("XOAUTH2");
                client.AuthenticationMechanisms.Remove("OAUTHBEARER");
                if (client.Capabilities.Contains(SmtpCapability.Authentication))
                    await client.AuthenticateAsync(UserOf(account, cfg), password!, ct);
            }
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>Quick check used by the account editor: can we log in?</summary>
    public static async Task<string> TestAsync(AccountConfig account, CredentialStore creds, CancellationToken ct)
    {
        using (var imap = await ConnectImapAsync(account, creds, ct))
        {
            await imap.Inbox.OpenAsync(FolderAccess.ReadOnly, ct);
            var count = imap.Inbox.Count;
            await imap.DisconnectAsync(true, ct);
            if (account.Smtp is null) return $"IMAP OK ({count} in Inbox)";
            using var smtp = await ConnectSmtpAsync(account, creds, ct);
            await smtp.DisconnectAsync(true, ct);
            return $"IMAP OK ({count} in Inbox), SMTP OK";
        }
    }
}
