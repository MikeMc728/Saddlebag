namespace Saddlebag.Core.Tests;

public class LaunchRequestTests
{
    [Fact]
    public void Email_links_and_taskbar_tasks_are_requests()
    {
        Assert.Equal("mailto:miley@mail.example?subject=Trailer", LaunchRequest.Normalise("mailto:miley@mail.example?subject=Trailer"));
        Assert.Equal("MAILTO:biddy@glenroe-cc.example", LaunchRequest.Normalise("\"MAILTO:biddy@glenroe-cc.example\""));
        Assert.Equal(LaunchRequest.Compose, LaunchRequest.Normalise("--COMPOSE"));
        Assert.Equal(LaunchRequest.GetMail, LaunchRequest.Normalise("--get-mail"));
    }

    [Fact]
    public void A_saved_email_counts_only_if_the_file_is_there()
    {
        var file = Path.Combine(TestSetup.NewDir(), "Quiz night.eml");
        File.WriteAllText(file, "Subject: Quiz night\r\n\r\nFriday.");
        Assert.Equal(Path.GetFullPath(file), LaunchRequest.Normalise("\"" + file + "\""));
        Assert.Null(LaunchRequest.Normalise(Path.Combine(TestSetup.NewDir(), "gone.eml")));
        Assert.Null(LaunchRequest.Normalise(Path.ChangeExtension(file, ".txt")));
    }

    [Fact]
    public void Anything_else_is_ignored()
    {
        Assert.Null(LaunchRequest.Normalise("--tray"));
        Assert.Null(LaunchRequest.Normalise("https://example.com"));
        Assert.Null(LaunchRequest.Normalise(""));
        Assert.Null(LaunchRequest.Normalise(null));
        Assert.Null(LaunchRequest.Normalise("mailto:" + new string('a', 40_000)));
        Assert.Equal(LaunchRequest.GetMail, LaunchRequest.FromArgs(["--tray", "--get-mail", "--compose"]));
        Assert.Null(LaunchRequest.FromArgs(["--tray", "--software-render"]));
    }
}
