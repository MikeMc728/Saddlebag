using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using MimeKit;
using Saddlebag.Core;
using Saddlebag.Core.Rendering;
using Saddlebag.Core.Storage;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>
/// A message in a window of its own: one from your mail (double-click it, or Enter, in the list), or a saved email
/// (.eml) opened from File Explorer. Shown as safely as in the main window (scripts off, pictures from the internet
/// blocked unless the sender is trusted or you allow them, links shown before they open), with its attachments.
/// </summary>
public sealed class MessageWindow : Window
{
    private const long MaxBytes = 60L << 20;

    private readonly MainWindow _main;
    private readonly byte[] _raw;
    private readonly MimeMessage _mime;
    private readonly WebView2 _view = new();
    private bool _allowRemote;
    private readonly ViewModels.MessageItem? _item;

    /// <summary>A message from your mail.</summary>
    public static void Open(MainWindow main, ViewModels.MessageItem item, bool allowRemote, IReadOnlyList<Core.Security.CheckFinding> findings)
    {
        try
        {
            var w = new MessageWindow(main, AppServices.Blobs.Read(item.Row.Blob), null, item, allowRemote, findings);
            w.Show();
            w.Activate();
        }
        catch (Exception ex)
        {
            Log.Error("Opening a message in its own window", ex);
            MessageBox.Show("Couldn't open that message: " + ex.Message, "Saddlebag", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>A saved email (.eml) file.</summary>
    public static void OpenFile(MainWindow main, string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Length > MaxBytes) { MessageBox.Show($"{info.Name} is too big to open ({info.Length >> 20} MB).", "Saddlebag"); return; }
            var w = new MessageWindow(main, File.ReadAllBytes(path), info.Name, null, false, []);
            w.Show();
            w.Activate();
        }
        catch (Exception ex)
        {
            Log.Error("Opening a saved email", ex);
            MessageBox.Show("Couldn't open that file as an email: " + ex.Message, "Saddlebag", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private MessageWindow(MainWindow main, byte[] raw, string? fileName, ViewModels.MessageItem? item, bool allowRemote,
        IReadOnlyList<Core.Security.CheckFinding> findings)
    {
        _main = main;
        _raw = raw;
        _item = item;
        _allowRemote = allowRemote;
        _mime = MessageParser.Load(raw);
        var subject = string.IsNullOrWhiteSpace(_mime.Subject) ? "(no subject)" : _mime.Subject;
        Title = $"{subject} - Saddlebag";
        Width = 900; Height = 760; MinWidth = 500; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        // ---- headings
        var head = new StackPanel { Margin = new Thickness(18, 14, 18, 8) };
        head.Children.Add(new TextBlock { Text = subject, FontSize = 19, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        head.Children.Add(Line("From", _mime.From.ToString(), bold: true));
        if (_mime.To.Count > 0) head.Children.Add(Line("To", _mime.To.ToString()));
        if (_mime.Cc.Count > 0) head.Children.Add(Line("Cc", _mime.Cc.ToString()));
        if (_mime.Date != DateTimeOffset.MinValue) head.Children.Add(Line("Date", _mime.Date.ToLocalTime().ToString("ddd d MMM yyyy, HH:mm")));
        var folder = item?.Row.FolderRole == Core.Storage.FolderRoles.Inbox ? "Inbox" : item?.Row.FolderName;
        var where = item is not null ? $"{folder} · {AppServices.Accounts.Get(item.Row.AccountId)}" : "Saved email: " + fileName;
        var file = new TextBlock { Text = where, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
        file.SetResourceReference(TextBlock.ForegroundProperty, "DimTextBrush");
        head.Children.Add(file);

        // ---- warnings, as the main window's bar shows them
        foreach (var f in findings.Where(f => f.Level is Core.Security.CheckLevel.Danger or Core.Security.CheckLevel.Warning).Take(3))
        {
            var bar = new Border { Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 8, 0, 0), BorderThickness = new Thickness(4, 0, 0, 0),
                Child = new TextBlock { Text = f.Text, TextWrapping = TextWrapping.Wrap } };
            bar.SetResourceReference(Border.BackgroundProperty, f.Level == Core.Security.CheckLevel.Danger ? "DangerBarBrush" : "WarnBarBrush");
            bar.SetResourceReference(Border.BorderBrushProperty, f.Level == Core.Security.CheckLevel.Danger ? "ErrorBrush" : "CautionBrush");
            head.Children.Add(bar);
        }

        // ---- buttons: reply and forward need the message in your mail (a reply needs an account and a thread)
        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var row = item?.Row ?? (_mime.MessageId is { Length: > 0 } id ? AppServices.Index.FindByMessageId(id) : null);
        foreach (var (label, mode) in new[] { ("Reply", ComposeMode.Reply), ("Reply all", ComposeMode.ReplyAll), ("Forward", ComposeMode.Forward) })
        {
            var b = Button(label);
            b.IsEnabled = row is not null;
            b.ToolTip = row is not null ? null : "Only for an email that's also in your mail";
            ToolTipService.SetShowOnDisabled(b, true);
            b.Click += (_, _) => ComposeWindow.Respond(mode, row!, _mime).Show();
            buttons.Children.Add(b);
        }
        if (item is not null)
        {
            var archive = Button("Archive");
            archive.Click += (_, _) => { _main.ArchiveFromWindow(item); Close(); };
            var delete = Button("Delete");
            delete.Click += (_, _) => { _main.DeleteFromWindow(item); Close(); };
            buttons.Children.Add(archive);
            buttons.Children.Add(delete);
        }
        var print = Button("Print");
        print.Click += (_, _) =>
        {
            try { _view.CoreWebView2?.ShowPrintUI(CoreWebView2PrintDialogKind.Browser); }
            catch (Exception ex) { Log.Error("Print", ex); }
        };
        buttons.Children.Add(print);
        var headers = Button("Headers");
        headers.Click += (_, _) => new HeadersWindow(_raw) { Owner = this }.Show();
        buttons.Children.Add(headers);
        head.Children.Add(buttons);

        var rendered = MessageRenderer.Render(_mime, allowRemote: allowRemote, allowInline: allowRemote || AppServices.Settings.ShowImages, darkPlainText: Themes.Current.Dark);
        if (rendered.HasHiddenImages && !allowRemote)
        {
            var pics = Button("Show pictures");
            pics.ToolTip = "Load this email's pictures from the internet (senders can see that it was opened)";
            pics.Click += (_, _) =>
            {
                _allowRemote = true;
                pics.IsEnabled = false;
                Show(MessageRenderer.Render(_mime, allowRemote: true, allowInline: true, darkPlainText: Themes.Current.Dark));
            };
            buttons.Children.Add(pics);
        }

        // ---- attachments
        var attachments = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var a in rendered.Attachments)
        {
            var size = a.Size >= 1048576 ? $"{a.Size / 1048576.0:N1} MB" : $"{Math.Max(1, a.Size / 1024)} KB";
            var b = Button($"{a.FileName}  ({size})");
            b.ToolTip = "Click to open, right-click to save";
            b.Click += (_, _) => _main.OpenAttachment(a);
            var save = new MenuItem { Header = "Save as…" };
            save.Click += (_, _) => _main.SaveAttachment(a);
            var open = new MenuItem { Header = "Open" };
            open.Click += (_, _) => _main.OpenAttachment(a);
            b.ContextMenu = new ContextMenu { Items = { open, save } };
            attachments.Children.Add(b);
        }
        if (attachments.Children.Count > 0) head.Children.Add(attachments);

        var divider = new Border { Height = 1 };
        divider.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(divider, Dock.Top);
        root.Children.Add(head);
        root.Children.Add(divider);
        root.Children.Add(_view);
        Content = root;

        Loaded += async (_, _) => { await InitViewAsync(); Show(rendered); };
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        Closed += (_, _) => _view.Dispose();
    }

    private async Task InitViewAsync()
    {
        var bg = (Color)FindResource("ReaderBackground");
        _view.DefaultBackgroundColor = System.Drawing.Color.FromArgb(bg.A, bg.R, bg.G, bg.B);
        var env = await AppServices.WebEnvironment;
        await _view.EnsureCoreWebView2Async(env);
        _view.AllowExternalDrop = false;
        var core = _view.CoreWebView2;
        var s = core.Settings;
        // Same lock-down as the main reader.
        s.IsScriptEnabled = false;
        s.AreDevToolsEnabled = false;
        s.AreDefaultScriptDialogsEnabled = false;
        s.IsWebMessageEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsStatusBarEnabled = true;
        s.IsZoomControlEnabled = true;
        core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Light;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            var uri = e.Request.Uri;
            var remote = uri.StartsWith("http:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("https:", StringComparison.OrdinalIgnoreCase);
            if (remote && !_allowRemote) e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "");
        };
        core.NavigationStarting += (_, e) =>
        {
            if (e.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || e.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase)
                || (e.Uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && new Uri(e.Uri).LocalPath.StartsWith(AppPaths.TempDir, StringComparison.OrdinalIgnoreCase)))
                return;
            e.Cancel = true;
            OpenLink(e.Uri);
        };
        core.NewWindowRequested += (_, e) => { e.Handled = true; OpenLink(e.Uri); };
    }

    private void Show(RenderedMessage r)
    {
        if (_view.CoreWebView2 is null) return;
        if (r.Html.Length < 1_500_000) _view.NavigateToString(r.Html);
        else
        {
            var path = Path.Combine(AppPaths.TempDir, "eml-view-" + Guid.NewGuid().ToString("N")[..8] + ".html");
            File.WriteAllText(path, r.Html);
            _view.CoreWebView2.Navigate(new Uri(path).AbsoluteUri);
        }
    }

    /// <summary>Email links start a message; web links open in the browser after showing where they really go.</summary>
    private void OpenLink(string uri)
    {
        if (uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) { ComposeWindow.FromMailto(uri, _main.CurrentAccount()).Show(); return; }
        if (!(uri.StartsWith("http:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("https:", StringComparison.OrdinalIgnoreCase))
            || !Uri.TryCreate(uri, UriKind.Absolute, out var u)) return;
        if (MessageBox.Show(this, $"Open this in your browser?\n\n{u.Host}\n{(uri.Length > 300 ? uri[..300] + "…" : uri)}",
                "Open link", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Opening a link", ex); }
    }

    private static TextBlock Line(string label, string value, bool bold = false)
    {
        var t = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        var l = new System.Windows.Documents.Run(label + ":  ");
        l.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "DimTextBrush");
        t.Inlines.Add(l);
        t.Inlines.Add(new System.Windows.Documents.Run(value) { FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal });
        return t;
    }

    private static Button Button(string text) => new() { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 6) };
}
