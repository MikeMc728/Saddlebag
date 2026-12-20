using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MimeKit;
using Saddlebag.Core.Security;
using Saddlebag.Core.Storage;

namespace Saddlebag.Views;

/// <summary>
/// Full headers (and source) of a message, with a plain-language summary of the checks that
/// matter for spotting fakes: SPF, DKIM and DMARC results, Return-Path and Reply-To mismatches,
/// and the servers it passed through.
/// </summary>
public sealed partial class HeadersWindow : Window
{
    private readonly byte[] _raw;
    private readonly TextBox _text;
    private bool _showingSource;

    public HeadersWindow(byte[] raw, bool incoming = true)
    {
        _raw = raw;
        var message = MessageParser.Load(raw);
        Title = "Headers - " + (string.IsNullOrWhiteSpace(message.Subject) ? "(no subject)" : message.Subject);
        Icon = Application.Current.MainWindow?.Icon;
        Width = 980;
        Height = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _text = new TextBox
        {
            IsReadOnly = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            AcceptsReturn = true,
            Text = HeaderBlock(raw),
        };

        var toggle = new Button { Content = "Show full source", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
        toggle.Click += (_, _) =>
        {
            _showingSource = !_showingSource;
            _text.Text = _showingSource ? FullSource(_raw) : HeaderBlock(_raw);
            toggle.Content = _showingSource ? "Show headers only" : "Show full source";
        };
        var copy = new Button { Content = "Copy", Padding = new Thickness(12, 4, 12, 4) };
        copy.Click += (_, _) => Clipboard.SetText(_text.Text);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(toggle);
        buttons.Children.Add(copy);

        var root = new DockPanel { Margin = new Thickness(14) };
        var summary = Summary(message, incoming);
        DockPanel.SetDock(summary, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(summary);
        root.Children.Add(buttons);
        root.Children.Add(_text);
        Content = root;
    }

    // ---------------------------------------------------------------- summary

    private static FrameworkElement Summary(MimeMessage m, bool incoming)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var from = m.From.Mailboxes.FirstOrDefault();
        var fromDomain = DomainOf(from?.Address);
        var returnPath = m.Headers[HeaderId.ReturnPath]?.Trim().Trim('<', '>');
        var replyTo = m.ReplyTo.Mailboxes.FirstOrDefault()?.Address;
        // Only the top Authentication-Results is trusted: it's the one your own server added.
        var auth = MailCheck.ReadAuth(m);
        var received = m.Headers.Where(h => h.Id == HeaderId.Received).Select(h => h.Value).ToList();

        int row = 0;
        void Add(string label, string value, Brush? color = null)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, Foreground = (Brush)Application.Current.FindResource("DimTextBrush"), Margin = new Thickness(0, 2, 10, 2) };
            var v = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
            if (color is not null) v.Foreground = color;
            Grid.SetRow(l, row); Grid.SetRow(v, row); Grid.SetColumn(v, 1);
            grid.Children.Add(l); grid.Children.Add(v);
            row++;
        }

        var good = (Brush)Application.Current.Resources["GoodBrush"];
        var bad = (Brush)Application.Current.FindResource("ErrorBrush");
        var warn = (Brush)Application.Current.Resources["CautionBrush"];

        Add("From", from is null ? "(none)" : $"{from.Name} <{from.Address}>".Trim());
        if (auth.CheckedBy is not null) Add("Checked by", auth.CheckedBy);

        foreach (var (name, result) in new[] { ("SPF", auth.Spf), ("DKIM", auth.Dkim), ("DMARC", auth.Dmarc) })
        {
            if (result is null) { Add(name, "not checked (no result recorded by the receiving server)"); continue; }
            var detail = name == "DKIM" && auth.DkimDomains.Any() ? $"  (signed by {string.Join(", ", auth.DkimDomains)})" : "";
            Add(name, result + detail, result == "pass" ? good : result is "fail" or "softfail" or "permerror" ? bad : warn);
        }

        foreach (var f in Services.AppServices.MailCheck.Analyze(m, incoming))
            Add(f.Level == CheckLevel.Danger ? "⚠ Warning" : "Caution", f.Text, f.Level == CheckLevel.Danger ? bad : warn);

        if (!string.IsNullOrEmpty(returnPath))
        {
            var rpDomain = DomainOf(returnPath);
            var related = SameOrg(rpDomain, fromDomain);
            Add("Return-Path", returnPath + (related ? "" : "   ← different domain from the sender (normal for mailing services, suspicious otherwise)"),
                related ? null : warn);
        }
        if (!string.IsNullOrEmpty(replyTo))
        {
            var related = SameOrg(DomainOf(replyTo), fromDomain);
            Add("Reply-To", replyTo + (related ? "" : "   ← replies would go somewhere else than the sender"), related ? null : bad);
        }
        if (m.MessageId is { } id) Add("Message-ID", id);
        if (received.Count > 0)
        {
            var origin = OriginServer(received[^1]);
            Add("Route", $"{received.Count} hop(s). Started at: {origin}");
        }
        return grid;
    }

    private static string OriginServer(string received)
    {
        var m = Regex.Match(received, @"from\s+(\S+)(?:\s+\(([^)]*)\))?", RegexOptions.IgnoreCase);
        return m.Success ? (m.Groups[2].Success ? $"{m.Groups[1].Value} ({m.Groups[2].Value})" : m.Groups[1].Value) : received.Split(';')[0].Trim();
    }

    private static string DomainOf(string? address) => MailCheck.DomainOf(address);

    private static bool SameOrg(string a, string b) => MailCheck.SameOrg(a, b);

    // -------------------------------------------------------------- raw text

    private static string HeaderBlock(byte[] raw)
    {
        var text = Encoding.UTF8.GetString(raw, 0, Math.Min(raw.Length, 512 * 1024));
        var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (end < 0) end = text.IndexOf("\n\n", StringComparison.Ordinal);
        return end > 0 ? text[..end] : text;
    }

    private static string FullSource(byte[] raw)
    {
        const int max = 4 * 1024 * 1024;
        var text = Encoding.UTF8.GetString(raw, 0, Math.Min(raw.Length, max));
        return raw.Length > max ? text + $"\r\n\r\n… ({raw.Length / 1048576.0:N1} MB in total; use Save as .eml for the whole file)" : text;
    }
}
