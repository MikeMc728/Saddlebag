using System.IO;
using System.Text;
using System.Windows;
using Saddlebag.Services;

namespace Saddlebag.Views;

/// <summary>
/// Testing aid (SADDLEBAG_SELFTEST=<report file>): opens a message window off-screen, checks the attachment
/// reminder, the "what you wrote" part, templates and spell checking, writes a report and quits. Sends nothing.
/// </summary>
public partial class ComposeWindow
{
    internal static async Task RunSelfTestAsync(string reportPath)
    {
        var report = new StringBuilder();
        void Check(string what, bool ok, string detail = "") => report.AppendLine($"{(ok ? "PASS" : "FAIL")}  {what}{(detail.Length > 0 ? "   [" + detail + "]" : "")}");

        async Task<ComposeWindow> Open(string bodyHtml, string subject)
        {
            var w = New(AppServices.Accounts.All.FirstOrDefault(), "test@example.invalid", subject);
            w._bodyHtml = bodyHtml + SignatureBlock(w.Account);
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = -20000; w.Top = 100; w.ShowActivated = false;
            w.Show();
            for (var i = 0; i < 100 && !w._editorReady; i++) await Task.Delay(100);
            return w;
        }

        try
        {
            // 1. A new message that mentions an attachment.
            var w = await Open("<div>Hi Anna,</div><div>Please see the report attached.</div>", "Report");
            Check("editor started", w._editorReady);
            var (html, text) = await w.NewPartAsync();
            Check("new part has my text", text.Contains("report attached"), text.ReplaceLineEndings(" | "));
            var hit = AttachmentWords.Match(w.SubjectBox.Text + "\n" + text);
            Check("attachment word spotted", hit.Success, hit.Value);
            var spell = await w.Editor.ExecuteScriptAsync("document.getElementById('ed').spellcheck");
            Check("spell checking on in the editor", spell == "true" == AppServices.Settings.SpellCheck, spell);
            Check("spell checking on in the subject", System.Windows.Controls.SpellCheck.GetIsEnabled(w.SubjectBox) == AppServices.Settings.SpellCheck,
                w.SubjectBox.Language.IetfLanguageTag);

            // 2. Templates: put one in at the top.
            var t = new ReplyTemplate { Name = "test", Html = "<b>Thanks</b>, talk soon." };
            await w.InsertTemplateAsync(t);
            var body = await w.GetBodyHtmlAsync();
            Check("template inserted", body.Contains("<b>Thanks</b>, talk soon."), body.Length > 160 ? body[..160] : body);
            w._sent = true; w.Close();

            // 3. A reply: the quoted original mentions an attachment, my text doesn't.
            var r = await Open("<div>Sounds good, see you then.</div><br><div class=\"sb-quoted\">On Mon 7 Dec, Bob wrote:</div>"
                               + "<blockquote type=\"cite\">I've attached the plan for Saturday.</blockquote>", "Re: Saturday");
            (html, text) = await r.NewPartAsync();
            Check("quote left out of my part", !text.Contains("plan for Saturday") && !text.Contains("Bob wrote") && text.Contains("Sounds good"), text.ReplaceLineEndings(" | "));
            Check("no attachment warning for words in the quote", !AttachmentWords.IsMatch(r.SubjectBox.Text + "\n" + text));
            Check("saved template html is just my part", html.Contains("Sounds good") && !html.Contains("blockquote") && !html.Contains("sb-signature"), html);
            r._sent = true; r.Close();

            // 4. A forward without the sb-quoted wrapper (older drafts): cut at the forwarded header.
            var f = await Open("<div>FYI</div><br><p>---------- Forwarded message ----------<br>From: x</p><div>The invoice is attached.</div>", "Fwd: invoice");
            (_, text) = await f.NewPartAsync();
            Check("forwarded part left out", text.Trim() == "FYI", text.ReplaceLineEndings(" | "));
            f._sent = true; f.Close();
        }
        catch (Exception ex) { report.AppendLine("ERROR " + ex); }

        await File.WriteAllTextAsync(reportPath, report.ToString());
    }
}
