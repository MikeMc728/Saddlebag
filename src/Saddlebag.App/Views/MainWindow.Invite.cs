using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MimeKit;
using Saddlebag.Core;
using Saddlebag.Core.Calendar;
using Saddlebag.Services;
using Saddlebag.ViewModels;

namespace Saddlebag.Views;

/// <summary>Calendar invitations: the event at a glance, with Accept / Maybe / Decline and Add to calendar.</summary>
public partial class MainWindow
{
    private void ShowInvite(MessageItem item, MimeMessage mime, bool danger)
    {
        InvitePanel.Child = null;
        InvitePanel.Visibility = Visibility.Collapsed;
        var invite = Invite.From(mime);
        if (invite is null) return;

        var account = AppServices.Accounts.All.FirstOrDefault(a => a.Id == item.Row.AccountId);
        var mine = account?.AllAddresses.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>();
        var me = invite.Attendees.FirstOrDefault(a => mine.Contains(a.Email));
        var incoming = IsIncoming(item.Row);

        var panel = new StackPanel();
        var title = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        title.Inlines.Add(new System.Windows.Documents.Run("  ") { FontFamily = (FontFamily)FindResource("IconFont"), Foreground = (Brush)FindResource("AccentBrush") });
        title.Inlines.Add(new System.Windows.Documents.Run(invite.Summary) { TextDecorations = invite.Cancelled ? TextDecorations.Strikethrough : null });
        panel.Children.Add(title);
        Line(invite.WhenText);
        if (!string.IsNullOrWhiteSpace(invite.Location)) Line("Where: " + invite.Location);
        if (invite.OrganizerEmail is { } oe) Line("From: " + (invite.OrganizerName is { Length: > 0 } on ? $"{on} <{oe}>" : oe));
        var others = invite.Attendees.Where(a => !mine.Contains(a.Email) && !a.Email.Equals(invite.OrganizerEmail, StringComparison.OrdinalIgnoreCase)).ToList();
        if (others.Count > 0) Line($"With: {string.Join(", ", others.Take(6).Select(a => a.Name ?? a.Email))}{(others.Count > 6 ? $" and {others.Count - 6} more" : "")}");

        // What kind of message this is, and where you stand.
        string? state = null;
        if (invite.Cancelled) state = "This event has been cancelled.";
        else if (invite.Method == "REPLY")
        {
            var who = invite.Attendees.FirstOrDefault();
            state = who is null ? "A reply to your invitation." : $"{who.Name ?? who.Email} {Word(who.Status)} your invitation.";
        }
        else if (AppServices.Settings.InviteResponses.TryGetValue(invite.Uid, out var answered))
            state = $"You {Word(answered)} this invitation.";
        var over = (invite.End ?? invite.Start) is { } last && last < DateTime.Now;
        if (over && state is null && !invite.Cancelled) state = "This event is over.";
        bool trusted;
        try { trusted = AppServices.MailCheck.IsTrustedSender(mime); } catch (Exception) { trusted = false; }
        if (!trusted && incoming && invite.Method is "REQUEST" or "PUBLISH")
            state = (state is null ? "" : state + " ") + "It's from a sender Saddlebag can't verify or hasn't seen before: only add it if you expected it.";
        if (danger) state = "Be careful: fake calendar invitations are a common trick. Don't add this one unless you're sure who sent it.";
        if (state is not null)
            panel.Children.Add(new TextBlock { Text = state, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
                Foreground = danger ? (Brush)FindResource("ErrorBrush") : (Brush)FindResource("DimTextBrush") });

        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        // Answer only real invitations addressed to you, from people who can be answered, when the message isn't suspect.
        if (!danger && !over && incoming && invite.Method == "REQUEST" && !invite.Cancelled && invite.OrganizerEmail is not null && account is { CanSend: true })
        {
            buttons.Children.Add(Btn("Accept", () => RespondAsync(invite, account, me, "ACCEPTED"), accent: true));
            buttons.Children.Add(Btn("Maybe", () => RespondAsync(invite, account, me, "TENTATIVE")));
            buttons.Children.Add(Btn("Decline", () => RespondAsync(invite, account, me, "DECLINED")));
        }
        if (!danger && !over && invite.Start is not null && invite.Method != "REPLY")
            buttons.Children.Add(Btn(invite.Cancelled ? "Open in calendar (to remove it)" : "Add to calendar", () => { OpenInCalendar(invite); return Task.CompletedTask; }));
        if (buttons.Children.Count > 0) panel.Children.Add(buttons);

        InvitePanel.Child = panel;
        InvitePanel.Visibility = Visibility.Visible;

        void Line(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            panel.Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
        }

        Button Btn(string text, Func<Task> click, bool accent = false)
        {
            var b = new Button { Content = text, Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 8, 0) };
            if (accent) b.SetResourceReference(StyleProperty, "AccentButtonStyle");
            b.Click += async (_, _) => { b.IsEnabled = false; try { await click(); } finally { b.IsEnabled = true; } };
            return b;
        }
    }

    private static string Word(string? partStat) => partStat?.ToUpperInvariant() switch
    {
        "ACCEPTED" => "accepted", "TENTATIVE" => "said maybe to", "DECLINED" => "declined", "DELEGATED" => "passed on", _ => "replied to",
    };

    /// <summary>Sends the organiser an iMIP reply ("Accepted: …"), as the address the invitation went to.</summary>
    private async Task RespondAsync(Invite invite, Core.Accounts.AccountConfig account, Attendee? me, string partStat)
    {
        var address = me?.Email ?? account.Email;
        var reply = invite.BuildReply(new MailboxAddress(account.FullName, address), partStat);
        StatusText.Text = $"Sending your answer to {invite.OrganizerEmail}…";
        try
        {
            await Task.Run(() => AppServices.Actions.SendAsync(account, reply, collectAddresses: false));
            AppServices.Settings.InviteResponses[invite.Uid] = partStat;
            AppServices.Settings.Save();
            StatusText.Text = $"Told {invite.OrganizerName ?? invite.OrganizerEmail} you {Word(partStat)} \"{invite.Summary}\".";
            Log.Info($"Invite reply {partStat} for {invite.Uid} to {invite.OrganizerEmail}");
            if (_shown is not null && _shownMime is not null) Render(_shown, _shownMime);
        }
        catch (Exception ex)
        {
            Log.Error("Invite reply", ex);
            StatusText.Text = "Couldn't send your answer: " + ex.Message;
        }
    }

    /// <summary>Hands the event to the PC's calendar app (Outlook, Windows Calendar…) as an .ics file.</summary>
    private void OpenInCalendar(Invite invite)
    {
        try
        {
            var dir = Path.Combine(AppPaths.TempDir, "open", Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            var name = string.Concat(invite.Summary.Split(Path.GetInvalidFileNameChars())).Trim();
            var path = Path.Combine(dir, (name.Length is > 0 and <= 60 ? name : "event") + ".ics");
            File.WriteAllText(path, invite.Raw);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("Open .ics", ex);
            StatusText.Text = "No calendar app opened it: " + ex.Message + ". Install one (e.g. Outlook) or import the .ics into Google Calendar.";
        }
    }
}
