using System.Windows;
using MimeKit;
using Saddlebag.Core;
using Saddlebag.Core.Security;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>Where links really go: shown on hover, and checked before opening when it matters.</summary>
public partial class MainWindow
{
    private Dictionary<string, LinkMismatch> _linkMismatches = new();
    private HashSet<string> _suspiciousLinks = new();
    private bool _linksNeedCare;      // message flagged as a possible fake
    private bool _linksFromTrusted;   // verified sender you know
    private string? _statusBeforeHover;

    /// <summary>Called for each message shown.</summary>
    private void PrepareLinks(MimeMessage mime, string? fromAddress, bool danger)
    {
        string? html = null;
        try { html = mime.HtmlBody; } catch (Exception) { }
        _linkMismatches = LinkCheck.FindMismatches(html);
        _suspiciousLinks = LinkCheck.Suspicious(_linkMismatches, fromAddress).Select(x => x.Href).ToHashSet();
        _linksNeedCare = danger;
        try { _linksFromTrusted = AppServices.MailCheck.IsTrustedSender(mime); }
        catch (Exception) { _linksFromTrusted = false; }
    }

    /// <summary>Hovering a link: say where it really goes, in the status bar.</summary>
    private void OnReaderStatusText(string text)
    {
        if (string.IsNullOrEmpty(text) || !Uri.TryCreate(text, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
        {
            if (_statusBeforeHover is not null) { StatusText.Text = _statusBeforeHover; _statusBeforeHover = null; }
            return;
        }
        _statusBeforeHover ??= StatusText.Text;
        var where = $"Link goes to {u.IdnHost}";
        if (_linkMismatches.TryGetValue(u.AbsoluteUri, out var mm))
            where += LinkCheck.IsClickTracker(mm.RealHost) ? $" (a click-counting service; the text shows {mm.ShownHost})" : $"  ⚠ the text shows {mm.ShownHost}";
        if (LinkCheck.IsOddHost(u)) where += "  ⚠ unusual address";
        StatusText.Text = where;
    }

    /// <summary>Before opening a web link: ask when the message is suspect or the link isn't what it shows.</summary>
    private bool ConfirmLink(Uri u)
    {
        string? why = null;
        if (_linkMismatches.TryGetValue(u.AbsoluteUri, out var mm) && _suspiciousLinks.Contains(mm.Href) && !_linksFromTrusted)
            why = $"The link text shows {mm.ShownHost}, but it really goes to {mm.RealHost}.";
        else if (LinkCheck.IsOddHost(u))
            why = u.IdnHost.Contains("xn--") ? $"It goes to {u.Host}, an international name that can imitate another site ({u.IdnHost})."
                                             : $"It goes straight to a numeric address ({u.Host}), which real companies rarely use.";
        else if (_linksNeedCare)
            why = "This message may be a fake (see the warning above it).";
        if (why is null) return true;

        Log.Info($"Link check asked about {u.Host}: {why}");
        return MessageBox.Show(this, $"Open this link?\n\n{why}\n\nIt goes to:\n{Shorten(u.AbsoluteUri)}\n\nOnly continue if you trust it. Never enter a password on a page you reached from an email you're unsure about.",
            "Check this link", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

        static string Shorten(string s) => s.Length > 160 ? s[..157] + "…" : s;
    }
}
