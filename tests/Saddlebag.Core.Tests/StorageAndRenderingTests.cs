using System.Text;
using MimeKit;
using Saddlebag.Core.Rendering;
using Saddlebag.Core.Storage;

namespace Saddlebag.Core.Tests;

public class StorageAndRenderingTests
{
    [Fact]
    public void Each_message_is_stored_once_under_its_hash()
    {
        var store = new BlobStore(TestSetup.NewDir());
        var bytes = Encoding.UTF8.GetBytes("From: a@b.c\r\nSubject: hi\r\n\r\nbody\r\n");
        var h1 = store.Put(bytes);
        var h2 = store.Put(bytes);
        Assert.Equal(h1, h2);
        Assert.Equal(BlobStore.HashOf(bytes), h1);
        Assert.Equal(bytes, store.Read(h1));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(store.PathFor(h1))!));
    }

    private static MimeMessage Html(string html)
    {
        var m = new MimeMessage();
        m.From.Add(MailboxAddress.Parse("a@b.c"));
        m.Body = new TextPart("html") { Text = html };
        return m;
    }

    [Fact]
    public void Remote_images_are_blocked_until_allowed()
    {
        var m = Html("<p>hi</p><img src=\"https://tracker.example.com/pixel.gif\">");
        var blocked = MessageRenderer.Render(m, allowRemote: false);
        Assert.True(blocked.HasHiddenImages);
        Assert.Contains("default-src 'none'", blocked.Html);
        Assert.DoesNotContain("img-src data: cid: https:", blocked.Html);

        var allowed = MessageRenderer.Render(m, allowRemote: true);
        Assert.Contains("https:", allowed.Html[..allowed.Html.IndexOf("</head>", StringComparison.Ordinal)]);
    }

    [Fact]
    public void Plain_text_has_a_margin_on_light_and_dark_pages()
    {
        var m = new MimeKit.MimeMessage { Subject = "Trailer", Body = new MimeKit.TextPart("plain") { Text = "Mind the tailgate, it sticks." } };
        foreach (var dark in new[] { true, false })
        {
            var r = MessageRenderer.Render(m, allowRemote: false, darkPlainText: dark);
            Assert.Contains("<div class=\"plain\">", r.Html);
            Assert.Contains(".plain{padding:14px 18px;", r.Html);
        }
    }

    [Fact]
    public void Scripts_are_never_allowed()
    {
        var r = MessageRenderer.Render(Html("<script>alert(1)</script><p>x</p>"), allowRemote: true);
        var csp = r.Html[..r.Html.IndexOf("</head>", StringComparison.Ordinal)];
        Assert.Contains("default-src 'none'", csp);
        Assert.DoesNotContain("script-src", csp);
    }

    [Fact]
    public void Plain_text_mail_is_shown_as_text_not_html()
    {
        var m = new MimeMessage();
        m.From.Add(MailboxAddress.Parse("a@b.c"));
        m.Body = new TextPart("plain") { Text = "<b>not bold</b>" };
        var r = MessageRenderer.Render(m, allowRemote: false);
        Assert.True(r.IsPlainText);
        Assert.DoesNotContain("<b>not bold</b>", r.Html);
    }
}
