using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Storage;
using Saddlebag.Services;
using Saddlebag.ViewModels;
using WinForms = System.Windows.Forms;

namespace Saddlebag.Views;

/// <summary>
/// Mail that came back: a red mark on your sent message, a panel saying who didn't get it and why (on the message and
/// on the report), and a pop-up when a report arrives, whoever it's from.
/// </summary>
public partial class MainWindow
{
    /// <summary>Fills the panel above the message, or hides it.</summary>
    private void ShowBounces(MessageItem item)
    {
        BouncePanel.Visibility = Visibility.Collapsed;
        try
        {
            var report = AppServices.Index.BounceReportOf(item.Row.Id);
            var sent = report.Count == 0 && item.Row.Bounced ? AppServices.Index.BouncesOf(item.Row.MessageId) : [];
            if (report.Count == 0 && sent.Count == 0) return;

            var panel = new StackPanel();
            if (report.Count > 0)
            {
                var original = report[0].OriginalMessageId is { } id ? AppServices.Index.FindByMessageId(id) : null;
                var subject = original?.Subject ?? report[0].OriginalSubject;
                panel.Children.Add(Bold(original is null
                    ? $"Your message \"{Nonblank(subject, "(no subject)")}\" wasn't delivered."
                    : $"Your message \"{Nonblank(subject, "(no subject)")}\" of {original.Date:ddd d MMM, HH:mm} wasn't delivered."));
                AddRecipients(panel, report);
                if (original is not null) panel.Children.Add(LinkButton("Show my message", () => GoTo(original.FolderId, original.LocationId)));
            }
            else
            {
                panel.Children.Add(Bold(sent.Count == 1 ? "This message wasn't delivered to one of its addresses." : $"This message wasn't delivered to {sent.Count} of its addresses."));
                AddRecipients(panel, sent);
                var reportRow = AppServices.Index.GetLocations(sent[0].ReportId).FirstOrDefault();
                if (reportRow is not null) panel.Children.Add(LinkButton("Show the report", () => GoTo(reportRow.FolderId, reportRow.LocationId)));
            }

            BouncePanel.Child = panel;
            BouncePanel.Background = (Brush)FindResource("DangerBarBrush");
            BouncePanel.BorderBrush = (Brush)FindResource("ErrorBrush");
            BouncePanel.Visibility = Visibility.Visible;
        }
        catch (Exception ex) { Log.Error("Showing a bounce", ex); }
    }

    private static void AddRecipients(StackPanel panel, IEnumerable<BounceInfo> list)
    {
        foreach (var b in list)
        {
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
            line.Inlines.Add(new System.Windows.Documents.Run(b.Recipient) { FontWeight = FontWeights.SemiBold });
            line.Inlines.Add(new System.Windows.Documents.Run(": " + b.Reason));
            panel.Children.Add(line);
            // What their server actually said, for looking up or passing on.
            var said = string.Join("  ", new[] { b.Status, b.Diagnostic }.Where(s => s.Length > 0));
            if (said.Length > 0)
                panel.Children.Add(new TextBox
                {
                    Text = said, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontSize = 11, BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent, Padding = new Thickness(0), Margin = new Thickness(0, 2, 0, 0),
                    Foreground = (Brush)Application.Current.FindResource("DimTextBrush"), ToolTip = "Their mail server's own words (select to copy)",
                });
        }
    }

    private static TextBlock Bold(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };

    private static Button LinkButton(string text, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>
    /// A report among new mail: says so in the status bar, and pops up even when pop-ups are limited to people you
    /// know (a report comes from a machine, but it's about your own mail). Returns the reports' location ids.
    /// </summary>
    private HashSet<long> AnnounceBounces(AccountConfig account, IReadOnlyList<MessageRow> rows)
    {
        var shown = new HashSet<long>();
        foreach (var row in rows)
        {
            var report = AppServices.Index.BounceReportOf(row.Id);
            if (report.Count == 0) continue;
            shown.Add(row.LocationId);
            var original = report[0].OriginalMessageId is { } id ? AppServices.Index.FindByMessageId(id) : null;
            var subject = Nonblank(original?.Subject ?? report[0].OriginalSubject, "(no subject)");
            var who = report.Count == 1 ? report[0].Recipient : $"{report[0].Recipient} and {report.Count - 1} more";
            StatusText.Text = $"Not delivered: \"{subject}\" to {who}. {report[0].Reason}";
            Log.Info($"Bounce for \"{subject}\": {string.Join(", ", report.Select(b => $"{b.Recipient} {b.Status}"))}");

            if (!AppServices.Settings.NotifyNewMail || _tray is null || (IsActive && WindowState != WindowState.Minimized)) continue;
            var target = original ?? row;
            _notified = (target.FolderId, target.LocationId);
            _tray.ShowBalloonTip(8000, "Your message wasn't delivered", $"\"{subject}\" to {who}\n{report[0].Reason}", WinForms.ToolTipIcon.Warning);
        }
        return shown;
    }

    /// <summary>Once: reads the reports already in your mail (new ones are read as they arrive).</summary>
    internal static void ScanOldBounces()
    {
        try
        {
            var found = 0;
            foreach (var (id, blob) in AppServices.Index.BounceCandidatesOnce())
            {
                try
                {
                    if (!AppServices.Blobs.Exists(blob)) continue;
                    using var s = AppServices.Blobs.Open(blob);
                    if (Bounces.Parse(MimeKit.MimeMessage.Load(s)) is not { } report) continue;
                    AppServices.Index.AddBounce(id, report);
                    found++;
                }
                catch (Exception ex) when (ex is System.IO.IOException or FormatException) { }
            }
            if (found > 0) Log.Info($"Found {found} delivery reports in older mail");
        }
        catch (Exception ex) { Log.Error("Looking for delivery reports", ex); }
    }
}
