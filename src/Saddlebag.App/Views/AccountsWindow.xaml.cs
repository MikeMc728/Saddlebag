using System.Net;
using System.Windows;
using Saddlebag.Core;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Import;
using Saddlebag.Core.Security;
using Saddlebag.Core.Sync;
using Saddlebag.Services;

namespace Saddlebag.Views;

public partial class AccountsWindow : Window
{
    private static readonly (string Label, TransportSecurity Value)[] SecurityChoices =
    [
        ("SSL/TLS (port 993 / 465)", TransportSecurity.SslOnConnect),
        ("STARTTLS (port 143 / 587)", TransportSecurity.StartTls),
        ("Automatic", TransportSecurity.Auto),
        ("None - unencrypted", TransportSecurity.None),
    ];

    private AccountConfig? _editing;
    private bool _isNew;

    public AccountsWindow()
    {
        InitializeComponent();
        foreach (var (label, _) in SecurityChoices) { ImapSecBox.Items.Add(label); SmtpSecBox.Items.Add(label); }
        DataFolderText.Text = $"Mail and settings for this PC are kept in:\n{AppPaths.DataRoot}";
        Reload();
        if (AppServices.Accounts.All.Count == 0) Add_Click(this, new RoutedEventArgs());
    }

    /// <summary>Opens on one account: the folder tree's "Account settings…".</summary>
    public AccountsWindow(string accountId) : this()
    {
        if (AppServices.Accounts.Get(accountId) is not null) Reload(accountId);
    }

    private void Reload(string? selectId = null)
    {
        AccountList.ItemsSource = AppServices.Accounts.All.ToList();
        var list = (List<AccountConfig>)AccountList.ItemsSource;
        AccountList.SelectedItem = list.FirstOrDefault(a => a.Id == selectId) ?? list.FirstOrDefault();
        Form.IsEnabled = AccountList.SelectedItem is not null || _isNew;
    }

    private void AccountList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (AccountList.SelectedItem is AccountConfig a) { _isNew = false; Load(a); }
    }

    private void Load(AccountConfig a, string? note = null)
    {
        _editing = a;
        Form.IsEnabled = true;
        EmailBox.Text = a.Email;
        FullNameBox.Text = a.FullName;
        NameBox.Text = a.Name;
        IntervalBox.Text = a.CheckIntervalMinutes.ToString();
        ImapHostBox.Text = a.Imap?.Host ?? "";
        ImapPortBox.Text = a.Imap is { Port: > 0 } ? a.Imap.Port.ToString() : "";
        ImapSecBox.SelectedIndex = IndexOf(a.Imap?.Security ?? TransportSecurity.SslOnConnect);
        ImapUserBox.Text = a.Imap?.UserName ?? "";
        SmtpHostBox.Text = a.Smtp?.Host ?? "";
        SmtpPortBox.Text = a.Smtp is { Port: > 0 } ? a.Smtp.Port.ToString() : "";
        SmtpSecBox.SelectedIndex = IndexOf(a.Smtp?.Security ?? TransportSecurity.SslOnConnect);
        SmtpUserBox.Text = a.Smtp?.UserName ?? "";
        SignatureBox.Text = a.Signature;
        AliasesBox.Text = string.Join(Environment.NewLine, a.Aliases);
        ImapPassBox.Password = "";
        SmtpPassBox.Password = "";
        var hasImap = AppServices.Credentials.Get(CredentialStore.ImapKey(a.Id)) is not null;
        var hasSmtp = AppServices.Credentials.Get(CredentialStore.SmtpKey(a.Id)) is not null;
        ImapPassHint.Text = hasImap ? "Saved. Leave blank to keep it." : "Not saved yet.";
        SmtpPassHint.Text = hasSmtp ? "Saved. Leave blank to keep it." : "Leave blank to use the incoming password.";
        ResultText.Text = "";

        var local = a.Kind == AccountKind.Local;
        ServerSection.Visibility = local ? Visibility.Collapsed : Visibility.Visible;
        TestButton.Visibility = local ? Visibility.Collapsed : Visibility.Visible;
        var ms = a.UsesMicrosoftSignIn;
        MicrosoftSection.Visibility = ms ? Visibility.Visible : Visibility.Collapsed;
        foreach (var e in new UIElement[] { ImapPassLabel, ImapPassPanel, SmtpPassLabel, SmtpPassPanel })
            e.Visibility = ms ? Visibility.Collapsed : Visibility.Visible;
        if (ms) _ = ShowMicrosoftStatusAsync(a);

        note ??= local ? "This account keeps its mail on this PC only. There's no server to check, so nothing new arrives in it."
            : a.IsGmail && !hasImap
            ? "Gmail needs an app password, not your normal Google password. Turn on 2-Step Verification, then create one at myaccount.google.com/apppasswords and paste it into both password boxes."
            : null;
        NoteText.Text = note ?? "";
        NoteBox.Visibility = note is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static int IndexOf(TransportSecurity s) => Array.FindIndex(SecurityChoices, c => c.Value == s);

    private async Task ShowMicrosoftStatusAsync(AccountConfig a)
    {
        var user = string.IsNullOrEmpty(a.Imap?.UserName) ? a.Email : a.Imap!.UserName;
        MicrosoftStatus.Text = $"As {user}. Checking…";
        bool signedIn;
        try { signedIn = await MicrosoftAuth.IsSignedInAsync(user); }
        catch (Exception) { signedIn = false; }
        if (_editing != a) return;
        MicrosoftStatus.Text = !MicrosoftAuth.IsConfigured
            ? $"As {user}. Microsoft sign-in isn't set up in this copy of Saddlebag, so this account can't connect."
            : signedIn ? $"As {user}. Signed in on this PC; no password is stored."
                       : $"As {user}. Not signed in on this PC yet: press Sign in again.";
        MicrosoftAgainButton.IsEnabled = MicrosoftAuth.IsConfigured;
    }

    private static bool IsMicrosoftDomain(string domain) =>
        domain is "outlook.com" or "hotmail.com" or "live.com" or "msn.com" or "outlook.ie" or "hotmail.co.uk" or "live.ie" or "live.co.uk";

    private async void MicrosoftSignIn_Click(object sender, RoutedEventArgs e) => await SignInWithMicrosoftAsync(null);

    private async void MicrosoftAgain_Click(object sender, RoutedEventArgs e)
    {
        if (_editing is { } a) await SignInWithMicrosoftAsync(a);
    }

    /// <summary>
    /// Browser sign-in, then sets up the account: a new one, or the one being edited / with the same address
    /// (switched to Microsoft sign-in with Microsoft's server settings).
    /// </summary>
    private async Task SignInWithMicrosoftAsync(AccountConfig? again)
    {
        if (!MicrosoftAuth.IsConfigured)
        {
            MessageBox.Show(this, "Microsoft sign-in isn't set up in this copy of Saddlebag (it was built without a Microsoft app ID).",
                "Sign in with Microsoft", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        ResultText.Text = "Sign in in the browser window that opened…";
        IsEnabled = false;
        MicrosoftAuth.SignInResult r;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var hint = again is null ? null : string.IsNullOrEmpty(again.Imap?.UserName) ? again.Email : again.Imap!.UserName;
            r = await MicrosoftAuth.SignInAsync(hint, cts.Token);
        }
        catch (Exception ex)
        {
            ResultText.Text = ex is OperationCanceledException ? "Sign-in timed out or was cancelled." : "✗ Sign-in didn't work: " + ex.Message;
            Log.Info("Microsoft sign-in: " + ex.Message);
            return;
        }
        finally { IsEnabled = true; Activate(); }

        // The Microsoft sign-in name (which logs in to IMAP/SMTP) can be any address, e.g. a non-Microsoft one, while the
        // mailbox is name@outlook.com: that one is the account's own address, used for sending.
        // The form's address only counts when it's a new account being typed in, never the account that happens to be selected.
        var typed = _isNew && EmailBox.Text.Trim() is { } t && t.Contains('@') ? t : null;
        var a = again ?? MicrosoftAccounts.FindExisting(AppServices.Accounts.All, r.Email, typed);
        var mailbox = a?.Email is { } e && e.Contains('@') ? e : typed ?? r.Email;
        if (r.Personal && !IsMicrosoftDomain(mailbox[(mailbox.IndexOf('@') + 1)..].ToLowerInvariant()))
        {
            var answer = InputDialog.Ask(this, "Your Outlook address",
                $"You signed in to Microsoft as {r.Email}. Which Outlook.com or Hotmail address is this mailbox? (It's the address mail is sent from.)", "");
            if (answer?.Trim() is { } x && x.Contains('@')) mailbox = x;
        }
        var isNew = a is null;
        a ??= new AccountConfig
        {
            Email = mailbox,
            FullName = r.DisplayName,
            Name = r.Personal ? "Outlook" : mailbox[(mailbox.IndexOf('@') + 1)..].Split('.')[0],
        };
        a.Email = mailbox;
        if (string.IsNullOrWhiteSpace(a.FullName)) a.FullName = r.DisplayName;
        if (isNew && AppServices.Accounts.All.Any(x => string.Equals(x.Name, a.Name, StringComparison.OrdinalIgnoreCase)))
            a.Name = mailbox;
        a.Kind = AccountKind.Imap;
        a.Auth = AuthMethod.Microsoft;
        a.Imap = new ServerConfig { Host = MicrosoftAuth.ImapHost, Port = 993, Security = TransportSecurity.SslOnConnect, UserName = r.Email };
        a.Smtp = new ServerConfig { Host = MicrosoftAuth.SmtpHostFor(r.Personal), Port = 587, Security = TransportSecurity.StartTls, UserName = r.Email };
        AppServices.Credentials.RemoveAccount(a.Id); // any old password is no use now
        AppServices.Accounts.Save(a);
        _isNew = false;
        Reload(a.Id);
        ResultText.Text = isNew ? $"✓ Signed in as {r.Email}. {a.Email} added; its mail is on the way." : $"✓ Signed in as {r.Email}.";
        AppServices.Sync.SyncNow(a.Id);
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        _isNew = true;
        AccountList.SelectedItem = null;
        Load(new AccountConfig(), "Enter your email address; common providers fill in their server settings.");
        EmailBox.Focus();
    }

    /// <summary>Fills in server settings for well-known providers.</summary>
    private void EmailBox_LostFocus(object sender, RoutedEventArgs e)
    {
        var email = EmailBox.Text.Trim();
        var at = email.IndexOf('@');
        if (at < 0) return;
        var domain = email[(at + 1)..].ToLowerInvariant();
        if (NameBox.Text.Length == 0) NameBox.Text = domain.StartsWith("gmail") ? "Gmail" : IsMicrosoftDomain(domain) ? "Outlook" : domain.Split('.')[0];
        if (_isNew && IsMicrosoftDomain(domain))
        {
            NoteText.Text = "Outlook.com and Hotmail no longer accept passwords from mail programs. Press \"Sign in with Microsoft…\" on the left instead.";
            NoteBox.Visibility = Visibility.Visible;
        }
        if (_editing?.Kind == AccountKind.Local) return;
        if (ImapUserBox.Text.Length == 0) ImapUserBox.Text = email;
        if (SmtpUserBox.Text.Length == 0) SmtpUserBox.Text = email;
        if (ImapHostBox.Text.Length > 0) return;

        (string imap, string smtp)? preset = domain switch
        {
            "gmail.com" or "googlemail.com" => ("imap.gmail.com", "smtp.gmail.com"),
            _ when IsMicrosoftDomain(domain) => ("outlook.office365.com", "smtp-mail.outlook.com"),
            "yahoo.com" or "yahoo.co.uk" or "yahoo.ie" => ("imap.mail.yahoo.com", "smtp.mail.yahoo.com"),
            "icloud.com" or "me.com" or "mac.com" => ("imap.mail.me.com", "smtp.mail.me.com"),
            "eircom.net" => ("imap.eircom.net", "smtp.eircom.net"),
            _ => null,
        };
        if (preset is { } p)
        {
            ImapHostBox.Text = p.imap; ImapPortBox.Text = "993"; ImapSecBox.SelectedIndex = IndexOf(TransportSecurity.SslOnConnect);
            SmtpHostBox.Text = p.smtp;
            var starttls = p.smtp.Contains("outlook") || p.smtp.Contains("icloud") || p.smtp.Contains("me.com");
            SmtpPortBox.Text = starttls ? "587" : "465";
            SmtpSecBox.SelectedIndex = IndexOf(starttls ? TransportSecurity.StartTls : TransportSecurity.SslOnConnect);
            if (domain.StartsWith("gmail") || domain.StartsWith("googlemail"))
            {
                NoteText.Text = "Gmail needs an app password, not your normal Google password. Turn on 2-Step Verification, then create one at myaccount.google.com/apppasswords.";
                NoteBox.Visibility = Visibility.Visible;
            }
        }
        else
        {
            ImapHostBox.Text = "mail." + domain; ImapPortBox.Text = "993"; ImapSecBox.SelectedIndex = IndexOf(TransportSecurity.SslOnConnect);
            SmtpHostBox.Text = "mail." + domain; SmtpPortBox.Text = "587"; SmtpSecBox.SelectedIndex = IndexOf(TransportSecurity.StartTls);
        }
    }

    private AccountConfig? Collect(out string? error)
    {
        error = null;
        var a = _editing ?? new AccountConfig();
        var email = EmailBox.Text.Trim();
        if (!email.Contains('@')) { error = "Enter your email address."; return null; }

        a.Aliases = AliasesBox.Text.Split(['\r', '\n', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => x.Contains('@') && !x.Equals(email, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var sig = SignatureBox.Text.Trim();
        a.Signature = sig.Length == 0 || sig.Contains('<') ? sig : WebUtility.HtmlEncode(sig).Replace("\r\n", "<br>").Replace("\n", "<br>");

        if (a.Kind == AccountKind.Local)
        {
            a.Email = email;
            a.FullName = FullNameBox.Text.Trim();
            a.Name = NameBox.Text.Trim().Length > 0 ? NameBox.Text.Trim() : email;
            return a;
        }

        if (!int.TryParse(ImapPortBox.Text, out var imapPort) || imapPort <= 0) { error = "IMAP port must be a number."; return null; }
        if (!int.TryParse(SmtpPortBox.Text, out var smtpPort) || smtpPort <= 0) { error = "SMTP port must be a number."; return null; }
        if (ImapHostBox.Text.Trim().Length == 0) { error = "Enter the incoming (IMAP) server."; return null; }

        a.Email = email;
        a.FullName = FullNameBox.Text.Trim();
        a.Name = NameBox.Text.Trim().Length > 0 ? NameBox.Text.Trim() : email;
        a.CheckIntervalMinutes = int.TryParse(IntervalBox.Text, out var iv) && iv > 0 ? iv : 10;
        a.Imap = new ServerConfig { Host = ImapHostBox.Text.Trim(), Port = imapPort, Security = SecurityChoices[Math.Max(0, ImapSecBox.SelectedIndex)].Value, UserName = ImapUserBox.Text.Trim() };
        a.Smtp = SmtpHostBox.Text.Trim().Length == 0 ? null
            : new ServerConfig { Host = SmtpHostBox.Text.Trim(), Port = smtpPort, Security = SecurityChoices[Math.Max(0, SmtpSecBox.SelectedIndex)].Value, UserName = SmtpUserBox.Text.Trim() };
        return a;
    }

    private void SavePasswords(AccountConfig a)
    {
        if (ImapPassBox.Password.Length > 0) AppServices.Credentials.Set(CredentialStore.ImapKey(a.Id), ImapPassBox.Password);
        if (SmtpPassBox.Password.Length > 0) AppServices.Credentials.Set(CredentialStore.SmtpKey(a.Id), SmtpPassBox.Password);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var a = Collect(out var error);
        if (a is null) { ResultText.Text = error; return; }
        SavePasswords(a);
        AppServices.Accounts.Save(a);
        _isNew = false;
        Reload(a.Id);
        ResultText.Text = "Saved.";
        AppServices.Sync.SyncNow(a.Id);
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        var a = Collect(out var error);
        if (a is null) { ResultText.Text = error; return; }

        // Test with what's typed, without saving it yet.
        var temp = new CredentialStore(System.IO.Path.Combine(AppPaths.TempDir, "test-secrets.json"));
        var imapPw = ImapPassBox.Password.Length > 0 ? ImapPassBox.Password : AppServices.Credentials.Get(CredentialStore.ImapKey(a.Id));
        var smtpPw = SmtpPassBox.Password.Length > 0 ? SmtpPassBox.Password : AppServices.Credentials.Get(CredentialStore.SmtpKey(a.Id));
        temp.Set(CredentialStore.ImapKey(a.Id), imapPw);
        temp.Set(CredentialStore.SmtpKey(a.Id), smtpPw);

        TestButton.IsEnabled = false;
        ResultText.Text = "Connecting…";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            ResultText.Text = "✓ " + await Task.Run(() => ImapConnector.TestAsync(a, temp, cts.Token));
        }
        catch (Exception ex)
        {
            ResultText.Text = "✗ " + ex.Message;
        }
        finally
        {
            temp.RemoveAccount(a.Id);
            TestButton.IsEnabled = true;
        }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (AccountList.SelectedItem is not AccountConfig a) return;
        if (MessageBox.Show(this, $"Remove {a} from Saddlebag?\n\nIts mail stays on the server; the copy on this PC is deleted.",
                "Saddlebag", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        AppServices.Accounts.Remove(a.Id);
        AppServices.Credentials.RemoveAccount(a.Id);
        if (a.UsesMicrosoftSignIn) _ = MicrosoftAuth.SignOutAsync(string.IsNullOrEmpty(a.Imap?.UserName) ? a.Email : a.Imap!.UserName);
        AppServices.Index.DeleteAccountData(a.Id);
        AppServices.Index.CollectGarbage(AppServices.Blobs);
        Reload();
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        if (ImportFromThunderbird(this)) Reload();
    }

    /// <summary>Imports accounts, saved passwords and address books from Thunderbird.</summary>
    public static bool ImportFromThunderbird(Window owner)
    {
        var profile = ThunderbirdImporter.FindProfiles().FirstOrDefault();
        if (profile is null)
        {
            MessageBox.Show(owner, "No Thunderbird profile was found on this PC.", "Saddlebag", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }

        var plan = ThunderbirdImporter.Analyze(profile);
        if (plan.NeedsPrimaryPassword)
        {
            var pw = InputDialog.Ask(owner, "Thunderbird primary password",
                "Thunderbird's saved passwords are locked with a primary password. Enter it to import them, or leave blank to skip passwords.", "", password: true);
            if (!string.IsNullOrEmpty(pw)) plan = ThunderbirdImporter.Analyze(profile, pw);
        }

        var lines = new List<string>();
        foreach (var a in plan.Accounts)
        {
            var pw = a.Account.UsesMicrosoftSignIn ? "signs in with Microsoft" : a.ImapPassword is not null ? "password found" : "needs a password";
            lines.Add(a.Supported ? $"•  {a.Account.Name} ({a.Account.Email}) - {pw}" : $"•  {a.Account.Email} - skipped, not IMAP");
        }
        foreach (var b in plan.Books)
            lines.Add($"•  {b.Name}: {b.Count} {(b.IsCollected ? "remembered addresses" : "contacts")}");
        if (plan.NeedsPrimaryPassword) lines.Add("\nPasswords stay locked (no primary password given).");

        if (MessageBox.Show(owner, "Found in Thunderbird:\n\n" + string.Join("\n", lines) + "\n\nImport these?",
                "Import from Thunderbird", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return false;

        var r = ThunderbirdImporter.Apply(plan, AppServices.Accounts, AppServices.Credentials, AppServices.Index);
        var notes = plan.Accounts.Where(a => a.Selected && a.Notes.Count > 0).Select(a => $"{a.Account.Name}: {string.Join(" ", a.Notes)}").ToList();
        MessageBox.Show(owner, $"Imported {r.Accounts} account(s), {r.Contacts} contacts and {r.Collected} remembered addresses."
                               + (r.AlreadyThere is { Count: > 0 } ? $"\n\nAlready set up, left as they are: {string.Join(", ", r.AlreadyThere)}" : "")
                               + (notes.Count > 0 ? "\n\n" + string.Join("\n\n", notes) : ""),
            "Import from Thunderbird", MessageBoxButton.OK, MessageBoxImage.Information);
        return true;
    }
}
