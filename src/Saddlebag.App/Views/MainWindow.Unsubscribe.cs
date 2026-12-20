using System.Diagnostics;
using System.Windows;
using MimeKit;
using Saddlebag.Core;
using Saddlebag.Core.Security;
using Saddlebag.Core.Storage;
using Saddlebag.Services;
using Saddlebag.ViewModels;

namespace Saddlebag.Views;

/// <summary>The Unsubscribe button: uses the list's own List-Unsubscribe header, never a link in the body.</summary>
public partial class MainWindow
{
    private UnsubscribeInfo? _unsub;

    /// <summary>Shown for list mail that isn't suspicious. Unsubscribing from spam just confirms your address is live.</summary>
    private void ShowUnsubscribe(MessageItem item, MimeMessage mime, bool danger)
    {
        _unsub = null;
        UnsubButton.Visibility = Visibility.Collapsed;
        if (danger || !IsIncoming(item.Row) || item.Row.FolderRole is FolderRoles.Junk or FolderRoles.Trash) return;
        var info = Unsubscribe.Parse(mime);
        if (info is null) return;
        _unsub = info;

        var from = item.Row.FromAddress ?? "";
        if (AppServices.Settings.Unsubscribed.TryGetValue(from.ToLowerInvariant(), out var when))
        {
            UnsubButton.Content = $"Unsubscribed {when:d MMM}";
            UnsubButton.ToolTip = $"You unsubscribed from {from} on {when:d MMM yyyy}. Lists can take a few days to stop; click to try again.";
        }
        else
        {
            UnsubButton.Content = "Unsubscribe";
            UnsubButton.ToolTip = info.Automatic
                ? $"Stop getting mail from {from}. Saddlebag asks the list to remove you; nothing opens."
                : $"Stop getting mail from {from}. Opens the list's unsubscribe page in your browser.";
        }
        UnsubButton.Visibility = Visibility.Visible;
    }

    private async void Unsubscribe_Click(object sender, RoutedEventArgs e)
    {
        if (_unsub is not { } info || _shown is not { } item || _shownMime is not { } mime) return;
        UnsubButton.IsEnabled = false;
        try
        {
            if (await UnsubscribeAsync(this, info, item.Row.FromAddress ?? "", item.Row.AccountId, mime) is { } done)
            {
                StatusText.Text = done;
                if (_shown == item) ShowUnsubscribe(item, mime, danger: false);
            }
        }
        finally { UnsubButton.IsEnabled = true; }
    }

    /// <summary>
    /// Asks, then leaves the list the best way it offers (one-click, an email, or its web page).
    /// Returns what happened for the status bar, or null if cancelled / it failed (the status bar says why).
    /// </summary>
    internal async Task<string?> UnsubscribeAsync(Window owner, UnsubscribeInfo info, string from, string accountId, MimeMessage mime, bool ask = true)
    {
        if (from.Length == 0) from = "this sender";
        var how = info.OneClick ? "Saddlebag will ask the list to remove you (one-click unsubscribe)."
                : info.MailTo is not null ? $"Saddlebag will send an unsubscribe email to {Address(info.MailTo)}."
                : $"Your browser will open the list's unsubscribe page:\n{info.Web!.Host}";
        if (ask && MessageBox.Show(owner, $"Unsubscribe from {from}?\n\n{how}", "Unsubscribe",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return null;

        try
        {
            string? done = null;
            if (info.OneClick)
            {
                StatusText.Text = $"Unsubscribing from {from}…";
                var (ok, detail) = await Unsubscribe.OneClickAsync(info.Web!);
                Log.Info($"Unsubscribe one-click {info.Web!.Host} for {from}: {detail}");
                if (ok) done = $"Unsubscribed from {from}.";
                else if (info.MailTo is null)
                {
                    // The list refused the one-click request: fall back to its page.
                    OpenWeb(info.Web!);
                    return $"The list didn't accept the request ({detail}); its page is open in your browser.";
                }
            }
            if (done is null && info.MailTo is not null)
            {
                var account = AppServices.Accounts.All.FirstOrDefault(a => a.Id == accountId);
                if (account is not { CanSend: true })
                {
                    // e.g. an account kept on this PC only can't send: let the user send it from another account.
                    ComposeWindow.FromMailto(info.MailTo, CurrentAccount()).Show();
                    return "This account can't send mail here; the unsubscribe email is ready to send from another account.";
                }
                var me = new MailboxAddress(account.FullName, SubscribedAddress(account, mime));
                StatusText.Text = $"Sending unsubscribe email to {Address(info.MailTo)}…";
                await Task.Run(() => AppServices.Actions.SendAsync(account, Unsubscribe.BuildMail(info.MailTo, me), collectAddresses: false));
                Log.Info($"Unsubscribe mail to {Address(info.MailTo)} for {from}");
                done = $"Unsubscribe email sent for {from}.";
            }
            if (done is null) { OpenWeb(info.Web!); return $"The unsubscribe page for {from} is open in your browser."; }

            AppServices.Settings.Unsubscribed[from.ToLowerInvariant()] = DateTime.Now;
            AppServices.Settings.Save();
            return done + " Lists can take a few days to stop.";
        }
        catch (Exception ex)
        {
            Log.Error("Unsubscribe", ex);
            StatusText.Text = "Couldn't unsubscribe: " + ex.Message;
            return null;
        }

        void OpenWeb(Uri u)
        {
            Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
            AppServices.Settings.Unsubscribed[from.ToLowerInvariant()] = DateTime.Now;
            AppServices.Settings.Save();
        }
    }
    /// <summary>Which of your addresses the list mails (an alias, maybe), so the request comes from that one.</summary>
    internal static string SubscribedAddress(Core.Accounts.AccountConfig account, MimeMessage mime)
    {
        var mine = account.AllAddresses.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = mime.To.Mailboxes.Concat(mime.Cc.Mailboxes).Select(m => m.Address)
            .Concat(mime.Headers.Where(h => h.Field.Equals("Delivered-To", StringComparison.OrdinalIgnoreCase)).Select(h => h.Value.Trim()));
        return candidates.FirstOrDefault(mine.Contains) ?? account.Email;
    }

    private static string Address(string mailto)
    {
        var rest = mailto["mailto:".Length..];
        var q = rest.IndexOf('?');
        return Uri.UnescapeDataString(q < 0 ? rest : rest[..q]);
    }
}
