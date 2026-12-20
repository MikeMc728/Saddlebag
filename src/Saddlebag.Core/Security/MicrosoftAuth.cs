using System.Security.Cryptography;
using Microsoft.Identity.Client;
using Saddlebag.Core.Sync;

namespace Saddlebag.Core.Security;

/// <summary>The account needs signing in to again (Microsoft sign-in expired, was withdrawn, or never happened on this PC).</summary>
public sealed class SignInRequiredException(string message) : MissingPasswordException(message);

/// <summary>
/// "Sign in with Microsoft" for Outlook.com, Hotmail, Live and Microsoft 365 mailboxes, which no longer take passwords over IMAP.
/// The sign-in happens in the user's own browser (OAuth 2.0 with PKCE, no password ever reaches Saddlebag); the
/// resulting tokens are kept in microsoft-signin.bin in the data folder, encrypted with Windows DPAPI for this Windows user.
/// </summary>
public static class MicrosoftAuth
{
    /// <summary>
    /// Saddlebag's app registration with Microsoft (Entra ID, "Accounts in any organizational directory and personal Microsoft accounts",
    /// public client, redirect URI http://localhost). A client ID is not a secret. Empty = Microsoft sign-in is off in this build;
    /// SADDLEBAG_MS_CLIENT_ID or the app's settings can supply one.
    /// </summary>
    public const string BuiltInClientId = "8f9ed923-25ee-4afb-bb8c-c2a93efe037e";

    private static string _clientId = Environment.GetEnvironmentVariable("SADDLEBAG_MS_CLIENT_ID") is { Length: > 0 } env ? env.Trim() : BuiltInClientId;

    public static string ClientId
    {
        get => _clientId;
        set { lock (Lock) { _clientId = value?.Trim() ?? ""; _app = null; } }
    }

    public static bool IsConfigured => Guid.TryParse(ClientId, out _);

    /// <summary>IMAP and SMTP on Exchange Online / Outlook.com (offline_access, for staying signed in, is added by MSAL).</summary>
    public static readonly string[] Scopes =
    [
        "https://outlook.office.com/IMAP.AccessAsUser.All",
        "https://outlook.office.com/SMTP.Send",
    ];

    /// <summary>The tenant every personal Microsoft account (Outlook.com, Hotmail, Live) belongs to.</summary>
    public const string ConsumerTenantId = "9188040d-6c67-4c5b-b112-36a304b66dad";

    public const string ImapHost = "outlook.office365.com";
    public static string SmtpHostFor(bool personal) => personal ? "smtp-mail.outlook.com" : "smtp.office365.com";

    private static readonly object Lock = new();
    private static readonly byte[] Entropy = "Saddlebag.microsoft-signin.v1"u8.ToArray();
    private static IPublicClientApplication? _app;

    /// <summary>Overridable for tests.</summary>
    public static string CacheFile { get; set; } = Path.Combine(AppPaths.DataRoot, "microsoft-signin.bin");

    private static IPublicClientApplication App
    {
        get
        {
            lock (Lock)
            {
                if (_app is not null) return _app;
                if (!IsConfigured) throw new SignInRequiredException("Microsoft sign-in isn't set up in this copy of Saddlebag.");
                var app = PublicClientApplicationBuilder.Create(ClientId)
                    .WithAuthority(AadAuthorityAudience.AzureAdAndPersonalMicrosoftAccount)
                    .WithRedirectUri("http://localhost")
                    .WithClientName("Saddlebag")
                    .Build();
                app.UserTokenCache.SetBeforeAccess(LoadCache);
                app.UserTokenCache.SetAfterAccess(SaveCache);
                return _app = app;
            }
        }
    }

    private static void LoadCache(TokenCacheNotificationArgs args)
    {
        try
        {
            if (!File.Exists(CacheFile)) return;
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(CacheFile), Entropy, DataProtectionScope.CurrentUser);
            args.TokenCache.DeserializeMsalV3(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or MsalClientException)
        {
            // Another Windows user's or PC's file, or damaged: start empty (accounts ask to sign in again).
        }
    }

    private static void SaveCache(TokenCacheNotificationArgs args)
    {
        if (!args.HasStateChanged) return;
        var data = ProtectedData.Protect(args.TokenCache.SerializeMsalV3(), Entropy, DataProtectionScope.CurrentUser);
        var tmp = CacheFile + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, CacheFile, overwrite: true);
    }

    public sealed record SignInResult(string Email, string DisplayName, bool Personal);

    /// <summary>Opens the browser for the user to sign in (and agree to mail access the first time).</summary>
    public static async Task<SignInResult> SignInAsync(string? loginHint, CancellationToken ct)
    {
        var request = App.AcquireTokenInteractive(Scopes)
            .WithUseEmbeddedWebView(false)
            .WithPrompt(Prompt.SelectAccount)
            .WithSystemWebViewOptions(new SystemWebViewOptions
            {
                HtmlMessageSuccess = Page("Signed in", "You can close this tab and go back to Saddlebag."),
                HtmlMessageError = Page("Sign-in didn't work", "Go back to Saddlebag for details. Error: {0} {1}"),
            });
        if (!string.IsNullOrWhiteSpace(loginHint)) request = request.WithLoginHint(loginHint.Trim());
        var r = await request.ExecuteAsync(ct);
        var name = r.ClaimsPrincipal?.FindFirst("name")?.Value ?? "";
        return new SignInResult(r.Account.Username, name, string.Equals(r.TenantId, ConsumerTenantId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A current access token for IMAP/SMTP, refreshed quietly when needed.</summary>
    public static async Task<string> GetAccessTokenAsync(string userName, CancellationToken ct)
    {
        var account = await FindAsync(userName)
                      ?? throw new SignInRequiredException($"Sign in with Microsoft for {userName} (Accounts > Sign in again).");
        try
        {
            return (await App.AcquireTokenSilent(Scopes, account).ExecuteAsync(ct)).AccessToken;
        }
        catch (MsalUiRequiredException)
        {
            throw new SignInRequiredException($"Microsoft wants you to sign in again for {userName} (Accounts > Sign in again).");
        }
    }

    public static async Task<bool> IsSignedInAsync(string userName) => IsConfigured && await FindAsync(userName) is not null;

    /// <summary>Forgets the sign-in on this PC (removing the account, or signing in as someone else).</summary>
    public static async Task SignOutAsync(string userName)
    {
        if (!IsConfigured) return;
        if (await FindAsync(userName) is { } account) await App.RemoveAsync(account);
    }

    private static async Task<IAccount?> FindAsync(string userName) =>
        (await App.GetAccountsAsync()).FirstOrDefault(a => string.Equals(a.Username, userName, StringComparison.OrdinalIgnoreCase));

    private static string Page(string title, string text) =>
        "<!DOCTYPE html><html><head><meta charset='utf-8'><title>Saddlebag</title></head>" +
        "<body style='font-family:Segoe UI,sans-serif;margin:15vh auto;max-width:34em;color:#222'>" +
        $"<h2>{title}</h2><p>{text}</p></body></html>";
}

/// <summary>Which existing account a Microsoft sign-in belongs to.</summary>
public static class MicrosoftAccounts
{
    /// <summary>
    /// An account that already signs in with Microsoft or is on Microsoft's mail servers, matched by the mailbox address or
    /// the sign-in name; null = the sign-in is for a new account. Never an account on any other server: signing in with
    /// Microsoft must not take over, say, your own domain's account.
    /// </summary>
    public static Accounts.AccountConfig? FindExisting(IEnumerable<Accounts.AccountConfig> accounts, string signInName, string? mailbox) =>
        accounts.FirstOrDefault(x =>
            (x.UsesMicrosoftSignIn || Import.ThunderbirdImporter.IsMicrosoftHost(x.Imap?.Host ?? "")) &&
            (Same(x.Email, mailbox) || Same(x.Email, signInName) || Same(x.Imap?.UserName, signInName)));

    private static bool Same(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}
