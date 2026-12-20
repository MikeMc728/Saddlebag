using System.IO;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MimeKit;
using MimeKit.Utils;
using Saddlebag.Core.Accounts;
using Saddlebag.Core.Rendering;
using Saddlebag.Core.Storage;
using Saddlebag.Core.Sync;
using Saddlebag.Services;
using Saddlebag.ViewModels;

namespace Saddlebag.Views;

public enum ComposeMode { New, Reply, ReplyAll, Forward, Draft }

public partial class ComposeWindow : Window
{
    private sealed class Attachment
    {
        public required string Name { get; init; }
        public string? FilePath { get; init; }
        public MimeEntity? Entity { get; init; }
        public long Size { get; init; }
    }

    private readonly List<Attachment> _attachments = new();
    private ComposeMode _mode = ComposeMode.New;
    private MimeMessage? _sourceMime;
    private string _initialBody = "";
    private string _initialFields = "";
    private string _messageId = MimeUtils.GenerateMessageId();
    private bool _editorReady;
    private bool _sent;
    private bool _busy;
    private string _bodyHtml = "";
    private MessageRow? _savedDraft;
    /// <summary>The message this answers: marked Answered once this goes.</summary>
    private MessageRow? _replyingTo;
    /// <summary>Opened from the send-later queue: closing must offer to keep it, even unchanged.</summary>
    private bool _askOnClose;

    private ComposeWindow()
    {
        InitializeComponent();
        // Spelling in the subject follows Windows' language (the message body has its own checker).
        SpellCheck.SetIsEnabled(SubjectBox, AppServices.Settings.SpellCheck);
        try { SubjectBox.Language = System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentUICulture.IetfLanguageTag); }
        catch (ArgumentException) { }
        foreach (var a in AppServices.Accounts.All.Where(a => a.CanSend)) FromBox.Items.Add(new ComboBoxItem { Content = a.FromDisplay + $"   ({a})", Tag = a });
        CommandBindings.Add(new CommandBinding(ComposeCommands.Send, async (_, _) => await SendAsync(), (_, e) => e.CanExecute = !_busy));
        CommandBindings.Add(new CommandBinding(ComposeCommands.SaveDraft, async (_, _) => await SaveDraftAsync(), (_, e) => e.CanExecute = !_busy));
        FromBox.SelectionChanged += (_, _) => _ = SwapSignatureAsync();
        Loaded += async (_, _) => await InitEditorAsync();
        Closing += OnClosing;
    }

    private AccountConfig? Account => (FromBox.SelectedItem as ComboBoxItem)?.Tag as AccountConfig;

    private void SelectAccount(AccountConfig? account)
    {
        var item = FromBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => ((AccountConfig)i.Tag).Id == account?.Id)
                   ?? FromBox.Items.OfType<ComboBoxItem>().FirstOrDefault();
        FromBox.SelectedItem = item;
        if (account is { CanSend: false } && item is not null)
            StatusText.Text = $"{account} can't send from Saddlebag yet, so this goes from {((AccountConfig)item.Tag)}.";
    }

    // ------------------------------------------------------------- factories

    public static ComposeWindow New(AccountConfig? account, string to = "", string subject = "", string body = "")
    {
        var w = new ComposeWindow();
        w.SelectAccount(account);
        w.ToBox.Text = to;
        w.SubjectBox.Text = subject;
        w._bodyHtml = (body.Length > 0 ? WebUtility.HtmlEncode(body).Replace("\n", "<br>") : "<br>") + SignatureBlock(w.Account);
        w.UpdateTitle();
        return w;
    }

    public static ComposeWindow FromMailto(string uri, AccountConfig? account)
    {
        // mailto:a@b.c?subject=..&body=..&cc=..
        var rest = uri["mailto:".Length..];
        var q = rest.IndexOf('?');
        var to = Uri.UnescapeDataString(q < 0 ? rest : rest[..q]);
        string subject = "", body = "", cc = "";
        if (q >= 0)
        {
            foreach (var pair in rest[(q + 1)..].Split('&'))
            {
                var eq = pair.IndexOf('=');
                if (eq < 0) continue;
                var v = Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
                switch (pair[..eq].ToLowerInvariant())
                {
                    case "subject": subject = v; break;
                    case "body": body = v; break;
                    case "cc": cc = v; break;
                }
            }
        }
        var w = New(account, to, subject, body);
        if (cc.Length > 0) { w.ShowCc(); w.CcBox.Text = cc; }
        return w;
    }

    public static ComposeWindow Respond(ComposeMode mode, MessageRow row, MimeMessage original)
    {
        var w = new ComposeWindow { _mode = mode, _sourceMime = original, _replyingTo = mode == ComposeMode.Forward ? null : row };
        var account = AppServices.Accounts.Get(row.AccountId);
        w.SelectAccount(account);

        var subject = original.Subject ?? "";
        var from = original.From.Mailboxes.FirstOrDefault();
        var when = original.Date.ToLocalTime().ToString("ddd d MMM yyyy 'at' HH:mm");
        var quoted = MessageRenderer.QuoteHtml(original);

        if (mode == ComposeMode.Forward)
        {
            w.SubjectBox.Text = Regex.IsMatch(subject, @"^(fwd?|fw):", RegexOptions.IgnoreCase) ? subject : "Fwd: " + subject;
            var header = $"<p>---------- Forwarded message ----------<br>From: {Enc(original.From.ToString())}<br>Date: {Enc(when)}<br>"
                         + $"Subject: {Enc(subject)}<br>To: {Enc(original.To.ToString())}"
                         + (original.Cc.Count > 0 ? $"<br>Cc: {Enc(original.Cc.ToString())}" : "") + "</p>";
            w._bodyHtml = "<br>" + SignatureBlock(account) + "<br><div class=\"sb-quoted\">" + header + quoted + "</div>";
            foreach (var a in MessageRenderer.GetAttachments(original))
                w._attachments.Add(new Attachment { Name = a.FileName, Entity = a.Entity, Size = a.Size });
        }
        else
        {
            w.SubjectBox.Text = Regex.IsMatch(subject, @"^re:", RegexOptions.IgnoreCase) ? subject : "Re: " + subject;
            var (replyTo, cc) = ReplyAddressing.For(original, account?.AllAddresses ?? [],
                AppServices.Accounts.All.SelectMany(a => a.AllAddresses), mode == ComposeMode.ReplyAll);
            w.ToBox.Text = string.Join(", ", replyTo.Select(m => m.ToString())) + (replyTo.Count > 0 ? ", " : "");
            if (cc.Count > 0) { w.ShowCc(); w.CcBox.Text = string.Join(", ", cc.Select(m => m.ToString())) + ", "; }

            var who = from is null ? "someone" : (string.IsNullOrWhiteSpace(from.Name) ? from.Address : $"{from.Name} &lt;{from.Address}&gt;");
            w._bodyHtml = "<br>" + SignatureBlock(account) + $"<br><div class=\"sb-quoted\">On {Enc(when)}, {who} wrote:</div>"
                          + "<blockquote type=\"cite\" style=\"border-left:3px solid #ccc;margin:0 0 0 4px;padding-left:10px;\">" + quoted + "</blockquote>";
        }
        w.RefreshAttachments();
        w.UpdateTitle();
        return w;
    }

    public static ComposeWindow FromDraft(MessageRow row, MimeMessage draft)
    {
        var w = new ComposeWindow { _mode = ComposeMode.Draft, _sourceMime = draft, _savedDraft = row };
        w.Fill(AppServices.Accounts.Get(row.AccountId), draft);
        return w;
    }

    /// <summary>A message taken back out of the send-later queue to change it.</summary>
    public static ComposeWindow FromScheduled(Core.Sync.OutboxEntry entry, MimeMessage message)
    {
        var w = new ComposeWindow { _mode = ComposeMode.Draft, _sourceMime = message, _askOnClose = true };
        w._replyingTo = entry.ReplyToLocationId is long loc ? AppServices.Index.GetRowByLocation(loc) : null;
        w.Fill(AppServices.Accounts.Get(entry.AccountId), message);
        w.StatusText.Text = $"Taken out of the queue (it was going {entry.SendAt:ddd d MMM HH:mm}). Send it, send it later, or save it as a draft.";
        return w;
    }

    private void Fill(AccountConfig? account, MimeMessage draft)
    {
        var w = this;
        w.SelectAccount(account);
        w.ToBox.Text = draft.To.ToString();
        if (draft.Cc.Count > 0 || draft.Bcc.Count > 0)
        {
            w.ShowCc();
            w.CcBox.Text = draft.Cc.ToString();
            w.BccBox.Text = draft.Bcc.ToString();
        }
        w.SubjectBox.Text = draft.Subject ?? "";
        w._messageId = draft.MessageId ?? w._messageId;
        w._bodyHtml = MessageRenderer.QuoteHtml(draft);
        foreach (var a in MessageRenderer.GetAttachments(draft))
            w._attachments.Add(new Attachment { Name = a.FileName, Entity = a.Entity, Size = a.Size });
        w.RefreshAttachments();
        w.UpdateTitle();
    }

    private static string Enc(string s) => WebUtility.HtmlEncode(s);

    private static string SignatureBlock(AccountConfig? a) =>
        a is null || string.IsNullOrWhiteSpace(a.Signature) ? "" : $"<div class=\"sb-signature\">-- <br>{a.Signature}</div>";

    private async Task SwapSignatureAsync()
    {
        if (!_editorReady) return;
        var sig = JsonSerializer.Serialize(SignatureBlock(Account));
        await Editor.ExecuteScriptAsync($$"""
            (function(){ var ed=document.getElementById('ed'); var old=ed.querySelector('.sb-signature');
              var tmp=document.createElement('div'); tmp.innerHTML={{sig}}; var neu=tmp.firstChild;
              if(old && neu) old.replaceWith(neu); else if(old) old.remove(); })();
            """);
    }

    // ---------------------------------------------------------------- editor

    private async Task InitEditorAsync()
    {
        try
        {
            await Editor.EnsureCoreWebView2Async(await AppServices.WebEnvironment);
            var core = Editor.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith("data:") && !e.Uri.StartsWith("about:")) e.Cancel = true; };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationCompleted += async (_, _) =>
            {
                _editorReady = true;
                await Editor.ExecuteScriptAsync("var ed=document.getElementById('ed'); ed.focus(); var r=document.createRange(); r.setStart(ed,0); r.collapse(true); var s=window.getSelection(); s.removeAllRanges(); s.addRange(r);");
                _initialBody = await GetBodyHtmlAsync();
                _initialFields = Fields();
                if (ToBox.Text.Length == 0) ToBox.Focus();
            };

            // Page scripts are blocked by the CSP; our own ExecuteScriptAsync calls still run.
            var html = "<!DOCTYPE html><html><head><meta charset=\"utf-8\">"
                       + "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; script-src 'none'; img-src data:; style-src 'unsafe-inline';\">"
                       + "<style>html,body{height:100%;margin:0;} body{background:#fff;color:#111;font-family:'Segoe UI',sans-serif;font-size:14px;}"
                       + "#ed{min-height:100%;padding:14px 18px;outline:none;box-sizing:border-box;} blockquote{color:#444;} img{max-width:100%;}</style>"
                       + "</head><body><div id=\"ed\" contenteditable=\"true\" spellcheck=\"" + (AppServices.Settings.SpellCheck ? "true" : "false") + "\">"
                       + _bodyHtml + "</div></body></html>";
            core.NavigateToString(html);
        }
        catch (Exception ex)
        {
            Log.Error("Compose editor", ex);
            StatusText.Text = "Couldn't start the editor: " + ex.Message;
        }
    }

    private async Task<string> GetBodyHtmlAsync()
    {
        if (!_editorReady) return _bodyHtml;
        var json = await Editor.ExecuteScriptAsync("document.getElementById('ed').innerHTML");
        return JsonSerializer.Deserialize<string>(json) ?? "";
    }

    private async void Format_Click(object sender, RoutedEventArgs e)
    {
        if (!_editorReady || sender is not Button { Tag: string cmd }) return;
        await Editor.ExecuteScriptAsync($"document.execCommand('{cmd}', false, null)");
        Editor.Focus();
    }

    private async void Link_Click(object sender, RoutedEventArgs e)
    {
        if (!_editorReady) return;
        var url = InputDialog.Ask(this, "Insert link", "Web address:", "https://");
        if (string.IsNullOrWhiteSpace(url) || url == "https://") return;
        await Editor.ExecuteScriptAsync($"document.execCommand('createLink', false, {JsonSerializer.Serialize(url.Trim())})");
        Editor.Focus();
    }

    // ----------------------------------------------------------- attachments

    private void Attach_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Attach files" };
        if (dlg.ShowDialog(this) == true) AddFiles(dlg.FileNames);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddFiles(files);
    }

    private void AddFiles(IEnumerable<string> files)
    {
        foreach (var f in files.Where(File.Exists))
            _attachments.Add(new Attachment { Name = Path.GetFileName(f), FilePath = f, Size = new FileInfo(f).Length });
        RefreshAttachments();
    }

    private void RefreshAttachments()
    {
        AttachmentPanel.Children.Clear();
        foreach (var a in _attachments)
        {
            var size = a.Size >= 1048576 ? $"{a.Size / 1048576.0:N1} MB" : $"{Math.Max(1, a.Size / 1024)} KB";
            var remove = new Button { Content = "",FontFamily = (System.Windows.Media.FontFamily)FindResource("IconFont"), FontSize = 10, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Remove" };
            var chip = new Border
            {
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(10, 3, 4, 3),
                CornerRadius = new CornerRadius(4),
                Background = (System.Windows.Media.Brush)FindResource("PaneAltBrush"),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock { Text = "",Style = (Style)FindResource("IconText") },
                        new TextBlock { Text = $"{a.Name}  ({size})", VerticalAlignment = VerticalAlignment.Center },
                        remove,
                    },
                },
            };
            var captured = a;
            remove.Click += (_, _) => { _attachments.Remove(captured); RefreshAttachments(); };
            AttachmentPanel.Children.Add(chip);
        }
        var total = _attachments.Sum(a => a.Size);
        StatusText.Text = total > 20 * 1048576 ? $"Attachments total {total / 1048576.0:N0} MB - many mail servers refuse messages over 20-25 MB." : "";
    }

    // ------------------------------------------------------------- building

    private void ShowCc()
    {
        CcLabel.Visibility = CcBox.Visibility = BccLabel.Visibility = BccBox.Visibility = Visibility.Visible;
        CcToggle.Visibility = Visibility.Collapsed;
    }

    private void CcToggle_Click(object sender, RoutedEventArgs e) { ShowCc(); CcBox.Focus(); }

    private void SubjectBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateTitle();

    private void UpdateTitle() => Title = SubjectBox.Text.Length > 0 ? SubjectBox.Text : "Write";

    private static InternetAddressList ParseAddresses(string text, string field)
    {
        var list = new InternetAddressList();
        var cleaned = text.Trim().TrimEnd(',', ';').Replace(';', ',');
        if (cleaned.Length == 0) return list;
        if (!InternetAddressList.TryParse(cleaned, out var parsed))
            throw new FormatException($"Couldn't understand the {field} addresses.");
        foreach (var mb in parsed.Mailboxes)
        {
            if (!Regex.IsMatch(mb.Address, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
                throw new FormatException($"\"{mb.Address}\" in {field} isn't an email address.");
            list.Add(mb);
        }
        return list;
    }

    private async Task<MimeMessage> BuildAsync(bool forSending)
    {
        var account = Account ?? throw new InvalidOperationException("Pick an account to send from.");
        var msg = new MimeMessage();
        msg.From.Add(new MailboxAddress(account.FullName, account.Email));
        msg.To.AddRange(ParseAddresses(ToBox.Text, "To"));
        msg.Cc.AddRange(ParseAddresses(CcBox.Text, "Cc"));
        msg.Bcc.AddRange(ParseAddresses(BccBox.Text, "Bcc"));
        if (forSending && msg.To.Count + msg.Cc.Count + msg.Bcc.Count == 0)
            throw new FormatException("Add at least one recipient.");
        msg.Subject = SubjectBox.Text;
        msg.Date = DateTimeOffset.Now;
        var at = account.Email.IndexOf('@');
        msg.MessageId = forSending ? MimeUtils.GenerateMessageId(at > 0 ? account.Email[(at + 1)..] : "saddlebag.local") : _messageId;

        if (_mode is ComposeMode.Reply or ComposeMode.ReplyAll && _sourceMime?.MessageId is { } parentId)
        {
            msg.InReplyTo = parentId;
            foreach (var r in _sourceMime.References) msg.References.Add(r);
            msg.References.Add(parentId);
        }
        else if (_mode == ComposeMode.Draft && _sourceMime is not null)
        {
            msg.InReplyTo = _sourceMime.InReplyTo;
            foreach (var r in _sourceMime.References) msg.References.Add(r);
        }

        var html = await GetBodyHtmlAsync();
        var builder = new BodyBuilder();

        // Pasted images arrive as data: URIs, which many mail apps won't show; send them as inline parts.
        html = Regex.Replace(html, @"src=""data:(?<type>image/[a-z0-9.+-]+);base64,(?<data>[^""]+)""", m =>
        {
            try
            {
                var bytes = Convert.FromBase64String(m.Groups["data"].Value);
                var type = ContentType.Parse(m.Groups["type"].Value);
                var res = builder.LinkedResources.Add($"image{builder.LinkedResources.Count + 1}.{type.MediaSubtype}", bytes, type);
                res.ContentId = MimeUtils.GenerateMessageId();
                return $"src=\"cid:{res.ContentId}\"";
            }
            catch (FormatException) { return m.Value; }
        }, RegexOptions.IgnoreCase);

        builder.HtmlBody = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"></head><body style=\"font-family:'Segoe UI',sans-serif;font-size:14px;\">"
                           + html + "</body></html>";
        builder.TextBody = MessageParser.HtmlToText(html);

        foreach (var a in _attachments)
        {
            if (a.FilePath is not null) builder.Attachments.Add(a.FilePath);
            else if (a.Entity is not null) builder.Attachments.Add(a.Entity);
        }
        msg.Body = builder.ToMessageBody();
        return msg;
    }

    // ---------------------------------------------------------- send / draft

    /// <summary>The checks before a message goes (now or later), then the message itself. Null = stop.</summary>
    private async Task<(AccountConfig Account, MimeMessage Message)?> PrepareAsync()
    {
        if (_busy) return null;
        var account = Account;
        if (account is null) { StatusText.Text = "Pick an account to send from."; return null; }
        if (SubjectBox.Text.Trim().Length == 0 &&
            MessageBox.Show(this, "Send without a subject?", "Saddlebag", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return null;
        if (!await AttachmentCheckAsync()) return null;

        try { return (account, await BuildAsync(forSending: true)); }
        catch (FormatException ex) { StatusText.Text = ex.Message; return null; }
    }

    // Words that usually mean a file should be with the message.
    private static readonly Regex AttachmentWords = new(
        @"\b(attach(ed|es|ing|ment|ments)?|enclos(ed|ing|ure)|PFA|please find)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>"Attached is…" with nothing attached: ask before it goes. False = go back.</summary>
    private async Task<bool> AttachmentCheckAsync()
    {
        if (_attachments.Count > 0) return true;
        var (_, text) = await NewPartAsync();
        var hit = AttachmentWords.Match(SubjectBox.Text + "\n" + text);
        if (!hit.Success) return true;
        return MessageBox.Show(this, $"You wrote \"{hit.Value}\", but nothing is attached.\n\nSend it without an attachment?",
            "Forgot the attachment?", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    }

    private sealed record NewPart(string html, string text);

    /// <summary>What you wrote yourself: the message without the quoted original, the forwarded part and the signature.</summary>
    private async Task<(string Html, string Text)> NewPartAsync()
    {
        if (!_editorReady) return ("", "");
        var json = await Editor.ExecuteScriptAsync("""
            (function(){
              var c = document.getElementById('ed').cloneNode(true);
              c.querySelectorAll('blockquote,.sb-signature,.sb-quoted').forEach(function(e){ e.remove(); });
              var h = c.innerHTML;
              var i = h.indexOf('---------- Forwarded message ----------');
              if (i >= 0) h = h.substring(0, i);
              var t = document.createElement('div'); t.innerHTML = h;
              document.body.appendChild(t); var text = t.innerText; t.remove();
              return { html: h, text: text };
            })()
            """);
        var part = JsonSerializer.Deserialize<NewPart>(json);
        return (part?.html ?? "", part?.text ?? "");
    }

    // ------------------------------------------------------------ send later

    private void Later_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = LaterButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (label, when) in TimePicker.SendChoices())
        {
            var mi = new MenuItem { Header = label };
            mi.Click += async (_, _) => await ScheduleAsync(when);
            menu.Items.Add(mi);
        }
        var pick = new MenuItem { Header = "Pick a date and time…" };
        pick.Click += async (_, _) =>
        {
            if (TimePicker.Pick(this, "Send at", "Send then") is { } when) await ScheduleAsync(when);
        };
        menu.Items.Add(new Separator());
        menu.Items.Add(pick);
        menu.Items.Add(new MenuItem { Header = "Saddlebag has to be running at that time (the tray is fine).", IsEnabled = false });
        menu.IsOpen = true;
    }

    private async Task ScheduleAsync(DateTime when)
    {
        if (await PrepareAsync() is not { } prepared) return;
        var (account, msg) = prepared;
        SetBusy(true, "Putting it in the queue…");
        try
        {
            var entry = AppServices.Outbox.Schedule(account, msg, when, _replyingTo?.LocationId);
            if (_savedDraft is not null)
            {
                var draft = _savedDraft;
                _ = Task.Run(() => AppServices.Actions.DeleteDraftAsync(draft));
            }
            (Application.Current.MainWindow as MainWindow)?.ScheduledNote(entry);
            _sent = true;
            Close();
        }
        catch (Exception ex)
        {
            Log.Error("Send later", ex);
            SetBusy(false, "Couldn't put it in the queue: " + ex.Message);
        }
    }

    // ------------------------------------------------------------- templates

    private void Templates_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = TemplatesButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var templates = AppServices.Settings.Templates;
        foreach (var t in templates.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
        {
            var mi = new MenuItem { Header = t.Name, ToolTip = Preview(t.Html) };
            var captured = t;
            mi.Click += async (_, _) => await InsertTemplateAsync(captured);
            menu.Items.Add(mi);
        }
        if (templates.Count == 0) menu.Items.Add(new MenuItem { Header = "No templates yet: write one, then save it below", IsEnabled = false });
        menu.Items.Add(new Separator());
        var save = new MenuItem { Header = "Save what I've written as a template…" };
        save.Click += async (_, _) => await SaveTemplateAsync();
        menu.Items.Add(save);
        if (templates.Count > 0 && Application.Current.MainWindow is MainWindow main)
        {
            var manage = new MenuItem { Header = "Rename or delete templates…" };
            manage.Click += (_, _) => SettingsWindow.ShowFor(main, "templates");
            menu.Items.Add(manage);
        }
        menu.IsOpen = true;
    }

    private static string Preview(string html)
    {
        var text = MessageParser.HtmlToText(html).Trim();
        return text.Length > 300 ? text[..300] + "…" : text;
    }

    private async Task InsertTemplateAsync(ReplyTemplate t)
    {
        if (!_editorReady) return;
        Editor.Focus();
        // At the cursor; if the cursor isn't in the message, at the top (above the quote).
        await Editor.ExecuteScriptAsync($$"""
            (function(h){
              var ed = document.getElementById('ed'); var s = window.getSelection();
              if (!s.rangeCount || !ed.contains(s.anchorNode)) {
                var r = document.createRange(); r.setStart(ed, 0); r.collapse(true); s.removeAllRanges(); s.addRange(r);
              }
              ed.focus();
              document.execCommand('insertHTML', false, h);
            })({{JsonSerializer.Serialize(t.Html)}})
            """);
    }

    private async Task SaveTemplateAsync()
    {
        var (html, text) = await NewPartAsync();
        if (text.Trim().Length == 0) { StatusText.Text = "Write the text first (above the quoted message), then save it as a template."; return; }
        var first = text.Trim().Split('\n')[0].Trim();
        var name = InputDialog.Ask(this, "Save as template", "Name for this template:", first.Length > 40 ? first[..40] : first);
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();
        var list = AppServices.Settings.Templates;
        var existing = list.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null &&
            MessageBox.Show(this, $"There's already a template called \"{name}\". Replace it?", "Saddlebag", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        list.RemoveAll(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        // Trailing blank lines from the editor aren't part of the template.
        html = Regex.Replace(html, @"(\s*<br\s*/?>\s*|\s*<div>\s*<br\s*/?>\s*</div>\s*)+$", "", RegexOptions.IgnoreCase);
        list.Add(new ReplyTemplate { Name = name, Html = html });
        AppServices.Settings.Save();
        StatusText.Text = $"Saved template \"{name}\". It's in the Templates menu in every message you write.";
    }

    private async Task SendAsync()
    {
        if (await PrepareAsync() is not { } prepared) return;
        var (account, msg) = prepared;

        var main = Application.Current.MainWindow as MainWindow;
        SetBusy(true, "Sending…");
        main?.SendStarted();
        try
        {
            // Undo send: the window steps aside while the message waits; Undo brings it back as it was.
            if (main is not null)
            {
                Hide();
                var undone = await main.HoldForUndoAsync(SubjectBox.Text.Trim() is { Length: > 0 } subj ? subj : "(no subject)");
                if (undone)
                {
                    Show();
                    Activate();
                    SetBusy(false, "Not sent. Make your changes and send again.");
                    return;
                }
            }
            await Task.Run(() => AppServices.Actions.SendAsync(account, msg));
            _sent = true;

            if (_replyingTo is { } original)
                _ = Task.Run(() => AppServices.Actions.SetFlagsAsync([original], MailFlags.Answered, true));
            if (_savedDraft is not null)
            {
                var draft = _savedDraft;
                _ = Task.Run(() => AppServices.Actions.DeleteDraftAsync(draft));
            }
            var sent = AppServices.Index.FindFolderByRole(account.Id, FolderRoles.Sent);
            AppServices.Sync.SyncNow(account.Id, sent?.Path ?? "INBOX");
            Close();
        }
        catch (Exception ex)
        {
            Log.Error("Send", ex);
            SetBusy(false, "");
            Show(); // it was hidden while waiting for Undo
            Activate();
            MessageBox.Show(this, "The message wasn't sent:\n\n" + ex.Message, "Saddlebag", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            main?.SendFinished();
        }
    }

    private async Task<bool> SaveDraftAsync()
    {
        if (_busy) return false;
        var account = Account;
        if (account is null) return false;
        MimeMessage msg;
        try { msg = await BuildAsync(forSending: false); }
        catch (FormatException ex) { StatusText.Text = ex.Message; return false; }

        SetBusy(true, "Saving draft…");
        try
        {
            var previous = _savedDraft;
            _savedDraft = await Task.Run(() => AppServices.Actions.SaveDraftAsync(account, msg, previous));
            _initialBody = await GetBodyHtmlAsync();
            _initialFields = Fields();
            SetBusy(false, $"Draft saved {DateTime.Now:HH:mm}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Save draft", ex);
            SetBusy(false, "Couldn't save the draft: " + ex.Message);
            return false;
        }
    }

    private void SetBusy(bool busy, string status)
    {
        _busy = busy;
        StatusText.Text = status;
        CommandManager.InvalidateRequerySuggested();
    }

    private void ToLabel_Click(object sender, MouseButtonEventArgs e) => ToBox.ShowSuggestions();
    private void CcLabel_Click(object sender, MouseButtonEventArgs e) => CcBox.ShowSuggestions();
    private void BccLabel_Click(object sender, MouseButtonEventArgs e) => BccBox.ShowSuggestions();

    private string Fields() => $"{ToBox.Text}\n{CcBox.Text}\n{BccBox.Text}\n{SubjectBox.Text}\n{_attachments.Count}";

    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_sent) return;
        // Cancel now (it can't be set after an await), decide, then close again.
        e.Cancel = true;
        if (_busy) return;

        var body = await GetBodyHtmlAsyncSafe();
        if (_askOnClose || body != _initialBody || Fields() != _initialFields)
        {
            var answer = MessageBox.Show(this, _askOnClose ? "This came out of the send-later queue. Save it as a draft (No throws it away)?" : "Save this message as a draft?",
                "Saddlebag", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return;
            if (answer == MessageBoxResult.Yes && !await SaveDraftAsync()) return;
        }
        _sent = true; // nothing more to ask
        Close();
    }

    private async Task<string> GetBodyHtmlAsyncSafe()
    {
        try { return await GetBodyHtmlAsync(); }
        catch (Exception) { return _initialBody; }
    }
}
