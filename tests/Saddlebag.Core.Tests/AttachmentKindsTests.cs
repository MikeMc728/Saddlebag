using MimeKit;
using Saddlebag.Core.Rendering;
using Saddlebag.Core.Security;

namespace Saddlebag.Core.Tests;

public class AttachmentKindsTests
{
    [Theory]
    [InlineData("invoice.exe.", "invoice.exe")]      // Windows drops trailing dots...
    [InlineData("invoice.exe . .", "invoice.exe")]   // ...and spaces
    [InlineData("run.bat ", "run.bat")]
    [InlineData(@"..\..\Startup\x.bat", ".._.._Startup_x.bat")] // no folders
    [InlineData("CON.txt", "_CON.txt")]              // device names can't be files
    [InlineData("nul", "_nul")]
    [InlineData("", "attachment")]
    [InlineData("...", "attachment")]
    [InlineData("Report Q3.pdf", "Report Q3.pdf")]
    public void Names_are_saved_as_Windows_would_keep_them(string given, string saved) =>
        Assert.Equal(saved, AttachmentKinds.SafeName(given));

    [Theory]
    [InlineData("invoice.exe.", true)]
    [InlineData("invoice.pdf.exe . ", true)]
    [InlineData("SETUP.EXE", true)]
    [InlineData("script.ps1 ", true)]
    [InlineData("settings.settingcontent-ms", true)]
    [InlineData("photo.jpg", false)]
    [InlineData("invoice.exe.pdf", false)]
    [InlineData("noextension", false)]
    public void Programs_are_recognised_whatever_the_name_ends_with(string name, bool program) =>
        Assert.Equal(program, AttachmentKinds.IsProgram(name));

    [Fact]
    public void Disk_images_are_recognised() => Assert.True(AttachmentKinds.IsDiskImage("files.ISO."));

    [Fact]
    public void A_long_name_keeps_its_file_type()
    {
        var name = new string('a', 300) + ".exe";
        var saved = AttachmentKinds.SafeName(name);
        Assert.Equal(AttachmentKinds.MaxNameLength, saved.Length);
        Assert.EndsWith(".exe", saved);
        Assert.True(AttachmentKinds.IsProgram(name));
    }

    private static MimeMessage WithAttachment(string fileName)
    {
        var m = new MimeMessage();
        m.From.Add(MailboxAddress.Parse("someone@example.org"));
        m.To.Add(MailboxAddress.Parse("me@example.com"));
        m.Subject = "Your invoice";
        var body = new BodyBuilder { TextBody = "See attached." };
        body.Attachments.Add(fileName, new byte[] { 0x4d, 0x5a }, ContentType.Parse("application/octet-stream"));
        m.Body = body.ToMessageBody();
        return m;
    }

    [Fact]
    public void The_reader_lists_the_attachment_under_the_name_it_will_be_saved_as()
    {
        var a = Assert.Single(MessageRenderer.GetAttachments(WithAttachment("invoice.exe.")));
        Assert.Equal("invoice.exe", a.FileName);
    }

    [Fact]
    public void The_safety_check_sees_through_a_trailing_dot()
    {
        var check = new MailCheck(() => new[] { "me@example.com" }, () => new HashSet<string>());
        var found = check.Analyze(WithAttachment("invoice.pdf.exe."));
        Assert.Contains(found, f => f.Level == CheckLevel.Danger && f.Text.Contains("invoice.pdf.exe is a program disguised as a pdf file"));
    }
}
